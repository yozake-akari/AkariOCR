using System;
using System.Collections.Generic;
using System.Linq;
using OcrApp.Forms;
using OcrApp.Ocr;

namespace OcrApp
{
    /// <summary>
    /// 帳票のページを読む。公式の NDLOCR-Lite にはない、次の補いをする（帳票の抜き出しのときだけ）。
    /// ・図版や表と判断されて中が読まれなかった領域を、切り出して読み直す
    /// ・ページの向きを確かめ、横向きや逆さまなら回して読み直す
    ///   見出しの位置を覚えているテンプレートでは、見出しが見本と同じ並びで見つかる向きを選ぶ。
    ///   覚えていなければ、見本と同じ書き方（横書き・縦書き）になる向きを選ぶ。
    /// </summary>
    internal static class FormPageReader
    {
        /// <summary>見出しがこの割合以上、見本と同じずれで見つかれば、向きは正しいとみなす。</summary>
        private const double GoodAlignment = 0.5;

        public static OcrImageResult Read(Func<RecognizeOptions, OcrImageResult> recognize, IReadOnlyList<FormField> fields, bool sampleVertical, bool checkDirection)
        {
            OcrImageResult best = recognize(new RecognizeOptions { RescanEmptyFigures = true, AutoRotate = true });
            bool anchors = fields != null && fields.Any(f => f.UsesHeading && f.HasHeadingPosition);
            if (!anchors && !checkDirection)
            {
                return best;
            }

            double Score(OcrImageResult r)
            {
                if (anchors)
                {
                    return FormExtractor.Align(r, fields).Quality + r.MeanConfidence * 0.01;
                }

                bool sameDirection = sampleVertical ? r.VerticalRatio >= 0.5 : r.VerticalRatio < 0.5;
                return (sameDirection ? 1 : 0) + r.MeanConfidence * 0.01;
            }

            bool LooksRight(OcrImageResult r)
            {
                if (anchors) return FormExtractor.Align(r, fields).Quality >= GoodAlignment;
                if (r.Lines.Count == 0) return true;
                return sampleVertical ? r.VerticalRatio >= 0.4 : r.VerticalRatio <= 0.6;
            }

            if (LooksRight(best))
            {
                return best;
            }

            double bestScore = Score(best);
            string note = best.OrientationNote;
            foreach (int rotation in new[] { 270, 90, 180, 0 })
            {
                if (rotation == best.Rotation) continue;
                OcrImageResult r = recognize(new RecognizeOptions { RescanEmptyFigures = true, Rotation = rotation });
                r.Rotation = rotation;
                double s = Score(r);
                if (s > bestScore + 0.001)
                {
                    best = r;
                    bestScore = s;
                }
                if (LooksRight(best)) break;
            }

            best.OrientationNote = note;
            return best;
        }
    }
}
