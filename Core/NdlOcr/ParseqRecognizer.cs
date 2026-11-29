// 文字列認識（PARSeq）。
// NDLOCR-Lite の src/parseq.py を C# に移植したもの。
// 元のプログラム：国立国会図書館 NDLOCR-Lite（CC BY 4.0）https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。
// 2026/11 版の parseq.py（「、」「。」の前後の半角スペースを取り除く処理）に対応。

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace OcrApp.NdlOcr
{
    public sealed class ParseqRecognizer : IDisposable
    {
        private readonly InferenceSession _session;
        private readonly IReadOnlyList<string> _charList;
        private readonly string _inputName;

        public int InputWidth { get; }
        public int InputHeight { get; }

        /// <summary>モデルの出力の「文字の種類」の数（確認用）。</summary>
        public int OutputClassCount { get; }

        public string ModelDescription { get; }

        public ParseqRecognizer(string modelPath, IReadOnlyList<string> charList, SessionOptions options)
        {
            _session = new InferenceSession(modelPath, options);
            _charList = charList;

            var input = _session.InputMetadata.First();
            _inputName = input.Key;
            int[] dims = input.Value.Dimensions;
            InputHeight = dims[2];
            InputWidth = dims[3];
            if (InputWidth <= 0 || InputHeight <= 0) throw new InvalidOperationException("文字認識モデルの入力サイズが読み取れません。");

            var output = _session.OutputMetadata.First();
            int[] odims = output.Value.Dimensions;
            OutputClassCount = odims.Length > 0 ? odims[odims.Length - 1] : -1;

            ModelDescription =
                $"入力: {input.Key}[{string.Join("x", dims)}] / 出力: {output.Key}[{string.Join("x", odims)}]";
        }

        /// <summary>1行の画像を読む。空の画像なら空文字列。</summary>
        public string Read(RgbImage lineImage) => ReadDetailed(lineImage).Text;

        /// <summary>
        /// 1行の画像を読み、文字ごとの確信度も返す。
        /// 読み取る文字は Read（本家の parseq.py）とまったく同じ。確信度は、本家が捨てている
        /// 「各位置での文字の候補ごとの値」から、こちらで計算して付け加えたもの。
        /// </summary>
        public RecognizedText ReadDetailed(RgbImage lineImage)
        {
            if (lineImage == null) return RecognizedText.Empty;

            // 前処理：縦長（高さ > 幅×0.8）なら反時計回りに90度回転してから縮小（OpenCV の INTER_LINEAR）
            RgbImage img = lineImage;
            if (img.Height > img.Width * 0.8)
            {
                img = img.RotateCounterClockwise();
            }
            RgbImage resized = ImageResize.Cv2Linear(img, InputWidth, InputHeight);

            int plane = InputWidth * InputHeight;
            var buffer = new float[3 * plane];
            for (int c = 0; c < 3; c++)
            {
                // Python 版は RGB の画像に [:,:,::-1] をかけているので、モデルには B, G, R の順で渡る
                int srcChannel = 2 - c;
                for (int p = 0; p < plane; p++)
                {
                    buffer[c * plane + p] = resized.Data[p * 3 + srcChannel] / 127.5f - 1.0f;
                }
            }
            var tensor = new DenseTensor<float>(buffer, new[] { 1, 3, InputHeight, InputWidth });

            using (var outputs = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) }))
            {
                var first = outputs.First();
                if (!(first.Value is Tensor<float> logits))
                {
                    throw new InvalidOperationException("文字認識モデルの出力の型が想定外です。");
                }

                // 形は [1, 文字数の上限, 文字の種類]。各位置で一番大きい種類を選ぶ
                int seqLen = logits.Dimensions[1];
                int classes = logits.Dimensions[2];
                float[] data = logits.ToArray();
                bool alreadyProbabilities = LooksLikeProbabilities(data, classes);

                var chars = new List<RecognizedChar>();
                double endConfidence = 1.0;
                for (int t = 0; t < seqLen; t++)
                {
                    int offset = t * classes;
                    int best = 0;
                    float bestValue = data[offset];
                    int second = -1;
                    float secondValue = float.NegativeInfinity;
                    for (int k = 1; k < classes; k++)
                    {
                        float v = data[offset + k];
                        // np.argmax と同じく、同じ値なら先に出た方
                        if (v > bestValue)
                        {
                            second = best;
                            secondValue = bestValue;
                            bestValue = v;
                            best = k;
                        }
                        else if (v > secondValue)
                        {
                            second = k;
                            secondValue = v;
                        }
                    }

                    // 確信度：この位置で選んだ候補の確率（softmax）。2番目の候補も記録する
                    double bestProb, secondProb;
                    if (alreadyProbabilities)
                    {
                        bestProb = bestValue;
                        secondProb = second >= 0 ? secondValue : 0;
                    }
                    else
                    {
                        double sum = 0;
                        for (int k = 0; k < classes; k++) sum += Math.Exp(data[offset + k] - bestValue);
                        bestProb = 1.0 / sum;
                        secondProb = second >= 0 ? Math.Exp(secondValue - bestValue) / sum : 0;
                    }

                    if (best == 0)
                    {
                        endConfidence = bestProb; // 「ここで終わり」と判断した自信（低いと、文字の抜けや余分の可能性）
                        break; // 0 は「ここで終わり」の印
                    }
                    int charIndex = best - 1;
                    if (charIndex >= _charList.Count) continue;
                    string secondChar = second > 0 && second - 1 < _charList.Count ? _charList[second - 1] : (second == 0 ? RecognizedChar.EndCandidate : "");
                    chars.Add(new RecognizedChar(_charList[charIndex], (float)bestProb, secondChar, (float)secondProb));
                }

                RemoveAsciiSpacesAroundJapanesePunctuation(chars);
                return new RecognizedText(chars, (float)endConfidence);
            }
        }

        /// <summary>出力がすでに確率（0〜1で、合計が1）になっているかを、最初の位置で確かめる。</summary>
        private static bool LooksLikeProbabilities(float[] data, int classes)
        {
            if (data.Length < classes) return false;
            double sum = 0;
            for (int k = 0; k < classes; k++)
            {
                float v = data[k];
                if (v < 0 || v > 1) return false;
                sum += v;
            }
            return Math.Abs(sum - 1.0) < 1e-3;
        }

        /// <summary>
        /// _remove_ascii_spaces_around_japanese_punctuation の再現。
        /// Python の str.replace と同じ順番・同じ規則で、文字のリストから半角スペースを取り除く。
        /// </summary>
        private static void RemoveAsciiSpacesAroundJapanesePunctuation(List<RecognizedChar> chars)
        {
            foreach (string p in new[] { "、", "。" })
            {
                // text.replace(" " + p, p)：左から順に、重ならないように置き換える
                for (int i = 0; i + 1 < chars.Count; i++)
                {
                    if (chars[i].Text == " " && chars[i + 1].Text == p)
                    {
                        chars.RemoveAt(i); // p は i に移る。次は p の次から調べる
                    }
                }
                // text.replace(p + " ", p)
                for (int i = 0; i + 1 < chars.Count; i++)
                {
                    if (chars[i].Text == p && chars[i + 1].Text == " ")
                    {
                        chars.RemoveAt(i + 1); // 次は、取り除いたスペースの次（今の i + 1）から調べる
                    }
                }
            }
        }

        public void Dispose() => _session.Dispose();
    }
}
