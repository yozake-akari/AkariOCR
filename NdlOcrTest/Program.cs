// NDLOCR-Lite のモデルを C# から動かす試作の確認用プログラム。
// 画像1枚を読み取り、結果を画面と NdlOcrTest_log.txt（この EXE と同じフォルダー）に書き出す。
//
// このプログラムが行うこと：
//   ・EXE と同じフォルダーの model\ と config\ からモデル・設定を読む
//   ・指定された画像を読む（変更しない）
//   ・NdlOcrTest_log.txt を書く（前回のログは上書き）
//
// 使い方：NdlOcrTest.exe 画像のパス [/form]
//   /form を付けると、帳票の抜き出しと同じ追加の処理（行のない図版の読み直し・向きの補正）をする。
//   付けなければ公式の NDLOCR-Lite と同じ処理。
// 通信、ファイルの削除、ほかのプログラムの起動は行わない。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OcrApp.NdlOcr;

namespace OcrApp
{
    internal static class Program
    {
        private static readonly StringBuilder Log = new StringBuilder();

        /// <summary>この値より確信度が低い文字を「要確認」としてログに出す（試験用の仮の値）。</summary>
        private const float LowConfidence = 0.9f;

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string logPath = Path.Combine(baseDir, "NdlOcrTest_log.txt");

            try
            {
                Write("NDLOCR-Lite C# 移植 試作テスト");
                Write($"日時: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                Write($"OS: {Environment.OSVersion} / 64ビット: {Environment.Is64BitProcess}");
                Write("");

                bool formMode = args.Any(a => string.Equals(a, "/form", StringComparison.OrdinalIgnoreCase));
                string[] paths = args.Where(a => !string.Equals(a, "/form", StringComparison.OrdinalIgnoreCase)).ToArray();
                string imagePath = paths.Length > 0 ? paths[0] : Ask("読み取る画像のパスを入力してください（PNG・JPEG・BMP・TIFF）: ");
                if (paths.Length == 0)
                {
                    formMode = Ask("帳票用の追加の処理（図版の読み直し・向きの補正）もしますか？ y / n: ").Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
                }
                imagePath = imagePath.Trim().Trim('"');
                if (!File.Exists(imagePath))
                {
                    Write("画像が見つかりません: " + imagePath);
                    return Finish(logPath, 1);
                }

                string modelDir = Path.Combine(baseDir, "model");
                string configDir = Path.Combine(baseDir, "config");

                var sw = Stopwatch.StartNew();
                using (NdlOcrEngine engine = NdlOcrEngine.Load(modelDir, configDir))
                {
                    Write($"モデルの読み込み: {sw.Elapsed.TotalSeconds:0.00} 秒");
                    Write("レイアウト認識: " + Path.GetFileName(engine.DetectorPath));
                    Write("  " + engine.Detector.ModelDescription);
                    Write($"  しきい値: 信頼度 > {engine.Detector.ConfThreshold}");
                    Write("文字認識30: " + Path.GetFileName(engine.Recognizer30Path) + " / " + engine.Recognizer30.ModelDescription);
                    Write("文字認識50: " + Path.GetFileName(engine.Recognizer50Path) + " / " + engine.Recognizer50.ModelDescription);
                    Write("文字認識100: " + Path.GetFileName(engine.Recognizer100Path) + " / " + engine.Recognizer100.ModelDescription);
                    Write($"クラス名: {engine.ClassNames.Length} 個（{string.Join(", ", engine.ClassNames)}）");

                    // 文字一覧の数と、モデルの出力の種類数が合っているかを確かめる（出力 = 文字数 + 終わりの印1つ のはず）
                    int expected = engine.CharList.Count + 1;
                    int actual = engine.Recognizer100.OutputClassCount;
                    Write($"文字一覧: {engine.CharList.Count} 文字 / モデルの出力の種類: {actual}（想定 {expected}）" +
                          (actual == expected ? " → 一致" : " → 【不一致：文字の対応がずれている可能性があります】"));
                    Write("");

                    var image = RgbImage.FromFile(imagePath);
                    Write($"画像: {Path.GetFileName(imagePath)}（{image.Width} × {image.Height}）");

                    sw.Restart();
                    NdlPageResult page = formMode
                        ? engine.Recognize(image, new NdlRecognizeOptions { RescanEmptyFigures = true, AutoRotate = true })
                        : engine.Recognize(image);
                    Write($"レイアウト認識: {page.DetectTime.TotalSeconds:0.00} 秒 / 読み順: {page.OrderTime.TotalSeconds:0.00} 秒 / 文字認識: {page.RecognizeTime.TotalSeconds:0.00} 秒");
                    Write(formMode ? "帳票用の追加の処理：あり" : "帳票用の追加の処理：なし（公式と同じ）");
                    if (formMode)
                    {
                        Write($"  向き：{page.Rotation}度" + (page.OrientationNote.Length > 0 ? $"（試した向き：{page.OrientationNote}）" : "（確信度が十分なので確かめていません）"));
                        Write($"  確信度の平均：{page.MeanConfidence:0.000}　縦書きの文字の割合：{page.VerticalRatio:0.00}");
                        if (page.RescannedRegions.Count == 0) Write("  読み直した図版：なし");
                        foreach (string r in page.RescannedRegions) Write("  読み直した図版：" + r);
                    }
                    Write("");

                    Write($"見つかった領域: {page.Detections.Count} 個");
                    foreach (var g in page.Detections.GroupBy(d => d.ClassName).OrderBy(g => g.Key))
                    {
                        Write($"  {g.Key}: {g.Count()}");
                    }
                    var countStat = page.Lines.GroupBy(l => l.ModelUsed).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}");
                    Write($"読み取った行: {page.Lines.Count} 行 / 使ったモデル: {string.Join(", ", countStat)}");
                    Write("");

                    Write("===== 行ごとの結果（読み順） =====");
                    int n = 1;
                    foreach (var line in page.Lines)
                    {
                        Write($"[{n++}] {line.TypeName} 縦={(line.IsVertical ? "はい" : "いいえ")} 区分={line.PredCharCount} モデル={line.ModelUsed} " +
                              $"枠の信頼度={line.LayoutConfidence:0.000} 文字の確信度={line.TextConfidence:0.000} 位置=({line.X},{line.Y}) 大きさ={line.Width}×{line.Height}");
                        Write("    " + line.Text);
                        var r = line.Recognition;
                        if (r != null)
                        {
                            var low = r.Chars.Select((ch, pos) => (ch, pos)).Where(x => x.ch.Confidence < LowConfidence).ToList();
                            foreach (var (c, idx) in low.Select(x => (x.ch, x.pos)))
                            {
                                Write($"    要確認 {idx + 1}文字目「{c.Text}」{c.Confidence:0.000}（2番目の候補「{c.SecondText}」{c.SecondConfidence:0.000}）");
                            }
                            if (r.EndConfidence < LowConfidence)
                            {
                                Write($"    要確認 行の終わり {r.EndConfidence:0.000}（文字の抜けや余分の可能性）");
                            }
                        }
                    }
                    Write("");

                    var lowLines = page.Lines.Count(l => l.TextConfidence < LowConfidence);
                    Write($"確信度が {LowConfidence} 未満の文字を含む行: {lowLines} 行 / {page.Lines.Count} 行");
                    Write("");

                    Write("===== 文字だけ（読み順） =====");
                    foreach (var line in page.Lines) Write(line.Text);
                    Write("");

                    Write("===== 見つかった領域（すべて） =====");
                    foreach (var d in page.Detections) Write("  " + d);
                    Write("");

                    Write("===== 大きい枠に覆われていたので消した領域 =====");
                    if (engine.Detector.LastSuppressed.Count == 0) Write("  なし");
                    foreach (var d in engine.Detector.LastSuppressed) Write("  " + d);
                    Write("");

                    Write("===== しきい値以下で捨てた領域（信頼度 0.05 超、原因調べ用） =====");
                    if (engine.Detector.LastRejected.Count == 0) Write("  なし");
                    foreach (var d in engine.Detector.LastRejected) Write("  " + d);
                    Write("");

                    Write("===== ページの構造（読み順を付けたあと） =====");
                    Write(page.PageXml.ToString());
                }

                return Finish(logPath, 0);
            }
            catch (Exception ex)
            {
                Write("");
                Write("エラーが発生しました:");
                Write(ex.ToString());
                return Finish(logPath, 2);
            }
        }

        private static string Ask(string prompt)
        {
            Console.Write(prompt);
            return Console.ReadLine() ?? "";
        }

        private static void Write(string text)
        {
            Console.WriteLine(text);
            Log.AppendLine(text);
        }

        private static int Finish(string logPath, int code)
        {
            try
            {
                File.WriteAllText(logPath, Log.ToString(), new UTF8Encoding(true));
                Console.WriteLine();
                Console.WriteLine("ログを保存しました: " + logPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ログを保存できませんでした: " + ex.Message);
            }
            Console.WriteLine("Enter キーで終了します。");
            Console.ReadLine();
            return code;
        }
    }
}
