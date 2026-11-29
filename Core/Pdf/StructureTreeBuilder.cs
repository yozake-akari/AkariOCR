using System.Collections.Generic;
using PdfSharp.Pdf;

namespace OcrApp.Pdf
{
    /// <summary>タグを付けるページと、そのページの段落（マーク付き内容）の数。</summary>
    public sealed class TaggedPage
    {
        public TaggedPage(PdfPage page, int paragraphCount)
        {
            Page = page;
            ParagraphCount = paragraphCount;
        }

        public PdfPage Page { get; }

        /// <summary>このページの MCID は 0 ～ ParagraphCount-1。</summary>
        public int ParagraphCount { get; }
    }

    /// <summary>
    /// 読み上げ用の基本的なタグ構造（論理構造ツリー）を作る。
    ///
    ///   StructTreeRoot
    ///     └ Document
    ///         ├ P（1ページ目の1番目の段落）
    ///         ├ P（1ページ目の2番目の段落）
    ///         └ …（ページ順・読み順）
    ///
    /// 各 P は、ページの描画命令中の「/P &lt;&lt;/MCID n&gt;&gt; BDC … EMC」と MCID で結び付く。
    /// スクリーンリーダーは、このツリーの順番で文章を読む。
    /// 見出し・表・図などの細かい種類分けは行わない（第一版の対象外）。
    /// </summary>
    public static class StructureTreeBuilder
    {
        public static void Build(PdfDocument document, PdfDictionary catalog, IReadOnlyList<TaggedPage> pages)
        {
            var root = new PdfDictionary(document);
            root.Elements.SetName("/Type", "/StructTreeRoot");
            document.Internals.AddObject(root);

            var documentElement = new PdfDictionary(document);
            documentElement.Elements.SetName("/Type", "/StructElem");
            documentElement.Elements.SetName("/S", "/Document");
            documentElement.Elements.SetReference("/P", root);
            document.Internals.AddObject(documentElement);

            var documentKids = new PdfArray(document);
            documentElement.Elements["/K"] = documentKids;
            root.Elements.SetReference("/K", documentElement);

            // ParentTree：ページごとに「MCID → 段落要素」の対応表を持つ
            var nums = new PdfArray(document);
            int key = 0;

            foreach (TaggedPage tagged in pages)
            {
                PdfPage page = tagged.Page;
                var parents = new PdfArray(document);

                for (int mcid = 0; mcid < tagged.ParagraphCount; mcid++)
                {
                    var paragraph = new PdfDictionary(document);
                    paragraph.Elements.SetName("/Type", "/StructElem");
                    paragraph.Elements.SetName("/S", "/P");
                    paragraph.Elements.SetReference("/P", documentElement);
                    paragraph.Elements.SetReference("/Pg", page);
                    paragraph.Elements.SetInteger("/K", mcid);
                    document.Internals.AddObject(paragraph);

                    documentKids.Elements.Add(paragraph.Reference);
                    parents.Elements.Add(paragraph.Reference);
                }

                document.Internals.AddObject(parents);
                nums.Elements.Add(new PdfInteger(key));
                nums.Elements.Add(parents.Reference);

                page.Elements.SetInteger("/StructParents", key);

                // Tab キーでの移動順を論理構造の順にする
                page.Elements.SetName("/Tabs", "/S");
                key++;
            }

            var parentTree = new PdfDictionary(document);
            parentTree.Elements["/Nums"] = nums;
            document.Internals.AddObject(parentTree);

            root.Elements.SetReference("/ParentTree", parentTree);
            root.Elements.SetInteger("/ParentTreeNextKey", key);

            catalog.Elements.SetReference("/StructTreeRoot", root);

            var markInfo = new PdfDictionary(document);
            markInfo.Elements.SetBoolean("/Marked", true);
            catalog.Elements["/MarkInfo"] = markInfo;
        }
    }
}
