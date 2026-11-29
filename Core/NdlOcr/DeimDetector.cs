// レイアウト認識（DEIMv2）。
// NDLOCR-Lite の src/deim.py を C# に移植したもの。
// 元のプログラム：国立国会図書館 NDLOCR-Lite（CC BY 4.0）https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。可視化（枠の描画）は省略。
// 2026/11 版の deim.py（同じ種類の重なった枠を消す _suppress_overlapping_regions）に対応。

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace OcrApp.NdlOcr
{
    public sealed class DeimDetector : IDisposable
    {
        // 画素の標準化に使う値（ImageNet の平均と標準偏差）
        private static readonly float[] Mean = { 0.485f, 0.456f, 0.406f };
        private static readonly float[] Std = { 0.229f, 0.224f, 0.225f };

        private readonly InferenceSession _session;
        private readonly string[] _classNames;
        private readonly string _imageInputName;
        private readonly string _sizeInputName;

        public int InputWidth { get; }
        public int InputHeight { get; }

        /// <summary>この値より高い信頼度の領域だけを残す（ocr.py の --det-conf-threshold の既定値 0.25）。</summary>
        public float ConfThreshold { get; set; } = 0.25f;

        /// <summary>
        /// 同じ種類の、より大きい枠にこの割合以上覆われた枠を消す（ocr.py の --det-overlap-threshold の既定値 0.9）。
        /// 0 にすると消さない。
        /// </summary>
        public double OverlapThreshold { get; set; } = 0.9;

        public string ModelDescription { get; }

        /// <summary>
        /// 確認用：直前の Detect で、信頼度が 0.05 より大きいのにしきい値以下で捨てた領域。
        /// 本家と結果が違うときの原因調べに使う。
        /// </summary>
        public List<NdlDetection> LastRejected { get; } = new List<NdlDetection>();

        public DeimDetector(string modelPath, string[] classNames, SessionOptions options)
        {
            _session = new InferenceSession(modelPath, options);
            _classNames = classNames;

            var inputs = _session.InputMetadata.ToList();
            if (inputs.Count < 2) throw new InvalidOperationException("レイアウト認識モデルの入力が2つではありません。モデルのファイルを確認してください。");
            _imageInputName = inputs[0].Key;
            _sizeInputName = inputs[1].Key;
            int[] dims = inputs[0].Value.Dimensions;
            InputHeight = dims[2];
            InputWidth = dims[3];
            if (InputWidth <= 0 || InputHeight <= 0) throw new InvalidOperationException("レイアウト認識モデルの入力サイズが読み取れません。");

            ModelDescription =
                "入力: " + string.Join(", ", inputs.Select(i => $"{i.Key}[{string.Join("x", i.Value.Dimensions)}] {i.Value.ElementType.Name}")) +
                " / 出力: " + string.Join(", ", _session.OutputMetadata.Select(o => $"{o.Key}[{string.Join("x", o.Value.Dimensions)}] {o.Value.ElementType.Name}"));
        }

        public List<NdlDetection> Detect(RgbImage image)
        {
            // 前処理：左上に寄せて正方形にし、モデルの入力サイズへ縮小（Pillow のバイキュービック）
            RgbImage square = image.PadToSquareTopLeft();
            int side = square.Width;
            RgbImage resized = ImageResize.PilBicubic(square, InputWidth, InputHeight);

            int plane = InputWidth * InputHeight;
            var buffer = new float[3 * plane];
            const float inv255 = 1f / 255f;
            for (int c = 0; c < 3; c++)
            {
                float mean = Mean[c];
                float invStd = 1f / Std[c];
                for (int p = 0; p < plane; p++)
                {
                    // Python と同じ順：(画素 × 1/255 − 平均) × (1/標準偏差)。元画像は RGB のまま
                    buffer[c * plane + p] = (resized.Data[p * 3 + c] * inv255 - mean) * invStd;
                }
            }
            var tensor = new DenseTensor<float>(buffer, new[] { 1, 3, InputHeight, InputWidth });

            var sizeTensor = new DenseTensor<long>(new long[] { InputHeight, InputWidth }, new[] { 1, 2 });

            var feeds = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(_imageInputName, tensor),
                NamedOnnxValue.CreateFromTensor(_sizeInputName, sizeTensor),
            };

            using (var outputs = _session.Run(feeds))
            {
                var list = outputs.ToList();
                if (list.Count != 3 && list.Count != 4 && list.Count != 6)
                {
                    throw new InvalidOperationException($"レイアウト認識モデルの出力の数が想定外です（{list.Count}個）。");
                }

                float[] labels = ToFloatArray(list[0].Value);
                float[] boxes = ToFloatArray(list[1].Value);
                float[] scores = ToFloatArray(list[2].Value);
                float[] counts = list.Count >= 4 ? ToFloatArray(list[3].Value) : null;
                float[] markdown = list.Count == 6 ? ToFloatArray(list[4].Value) : null;

                // 座標の倍率。Python 版は縦も横も input_width で割り、float32 にしてから掛けている
                float scale = (float)((double)side / InputWidth);

                var result = new List<NdlDetection>();
                LastRejected.Clear();
                LastSuppressed.Clear();
                int n = scores.Length;
                for (int i = 0; i < n; i++)
                {
                    float score = scores[i];
                    bool accepted = score > ConfThreshold;
                    if (!accepted && !(score > 0.05f)) continue;

                    int classIndex = (int)labels[i] - 1; // ラベルは1始まり
                    if (classIndex < 0) classIndex += _classNames.Length; // Python の負の添字と同じ扱い
                    string name = classIndex >= 0 && classIndex < _classNames.Length ? _classNames[classIndex] : "unknown";

                    var det = new NdlDetection
                    {
                        ClassIndex = classIndex,
                        ClassName = name,
                        Confidence = score,
                        X0 = ClipTrunc((float)(boxes[i * 4 + 0] * scale), side),
                        Y0 = ClipTrunc((float)(boxes[i * 4 + 1] * scale), side),
                        X1 = ClipTrunc((float)(boxes[i * 4 + 2] * scale), side),
                        Y1 = ClipTrunc((float)(boxes[i * 4 + 3] * scale), side),
                        PredCharCount = counts != null ? counts[i] : 100f,
                        PredMarkdown = markdown != null ? markdown[i] : 0f,
                    };
                    if (accepted) result.Add(det);
                    else LastRejected.Add(det);
                }
                return SuppressOverlappingRegions(result);
            }
        }

        /// <summary>
        /// _suppress_overlapping_regions の再現。
        /// 面積の大きい順に見ていき、同じ種類のより大きい枠に、自分の面積の OverlapThreshold 以上が
        /// 重なっている枠を消す。消されなかった枠は元の順番のまま返す。
        /// </summary>
        private List<NdlDetection> SuppressOverlappingRegions(List<NdlDetection> detections)
        {
            if (OverlapThreshold == 0) return detections;

            int n = detections.Count;
            var areas = new long[n];
            for (int i = 0; i < n; i++)
            {
                var d = detections[i];
                areas[i] = (long)Math.Max(0, d.X1 - d.X0) * Math.Max(0, d.Y1 - d.Y0);
            }

            // sorted(..., reverse=True) と同じく、面積が同じなら元の順番を保つ
            var order = Enumerable.Range(0, n).OrderByDescending(i => areas[i]).ToList();
            var keptByClass = new Dictionary<int, List<int>>();
            var suppressed = new HashSet<int>();
            foreach (int index in order)
            {
                long area = areas[index];
                if (area <= 0) continue;
                var d = detections[index];
                if (!keptByClass.TryGetValue(d.ClassIndex, out var kept))
                {
                    kept = new List<int>();
                    keptByClass[d.ClassIndex] = kept;
                }
                bool isSuppressed = false;
                foreach (int other in kept)
                {
                    if (areas[other] <= area) continue;
                    var o = detections[other];
                    long inter = (long)Math.Max(0, Math.Min(d.X1, o.X1) - Math.Max(d.X0, o.X0))
                               * Math.Max(0, Math.Min(d.Y1, o.Y1) - Math.Max(d.Y0, o.Y0));
                    if ((double)inter / area >= OverlapThreshold)
                    {
                        suppressed.Add(index);
                        isSuppressed = true;
                        break;
                    }
                }
                if (!isSuppressed) kept.Add(index);
            }

            if (suppressed.Count == 0) return detections;
            LastSuppressed.Clear();
            var result = new List<NdlDetection>();
            for (int i = 0; i < n; i++)
            {
                if (suppressed.Contains(i)) LastSuppressed.Add(detections[i]);
                else result.Add(detections[i]);
            }
            return result;
        }

        /// <summary>確認用：直前の Detect で、大きい枠に覆われていたために消した領域。</summary>
        public List<NdlDetection> LastSuppressed { get; } = new List<NdlDetection>();

        private static int ClipTrunc(float v, int max)
        {
            // numpy の astype(int32)（0方向への切り捨て）→ clip(0, max)
            if (double.IsNaN(v)) return 0;
            if (v > int.MaxValue) v = int.MaxValue;
            if (v < int.MinValue) v = int.MinValue;
            int t = (int)v;
            return t < 0 ? 0 : (t > max ? max : t);
        }

        /// <summary>出力のテンソルの型（float・long・int・double）にかかわらず float の配列にする。</summary>
        internal static float[] ToFloatArray(object value)
        {
            switch (value)
            {
                case Tensor<float> f: return f.ToArray();
                case Tensor<long> l: return l.ToArray().Select(x => (float)x).ToArray();
                case Tensor<int> n: return n.ToArray().Select(x => (float)x).ToArray();
                case Tensor<double> d: return d.ToArray().Select(x => (float)x).ToArray();
                default:
                    throw new InvalidOperationException("モデルの出力の型が想定外です：" + (value?.GetType().Name ?? "null"));
            }
        }

        public void Dispose() => _session.Dispose();
    }
}
