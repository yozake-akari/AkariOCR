【フォルダー構成】
  AkariOCR.sln         … これをダブルクリックすると Visual Studio で開きます
  OCR\               … 本番用の画面付きプログラム（AkariOCR.exe）
  NdlOcrTest\        … 確認用のコンソールプログラム（NdlOcrTest.exe）。配布はしません
  Core\              … 共通の処理（OCR・PDF・帳票）。Core\NdlOcr が NDLOCR-Lite の移植部分
  Docs\              … 配布物に入れる説明書とライセンス表記
  NdlModels\         … NDLOCR-Lite のモデルと設定を置く場所（GitHub には入れない）

【開発用の準備】
  NdlModels\model に deim-…onnx と parseq-…onnx（30・50・100の3つ）を置きます。
  NdlModels\config に ndl.yaml と NDLmoji.yaml を置きます。
  Docs に DINOv3-LICENSE.md（DINOv3 ライセンスの全文）を置きます。

【開発中の実行（Debug）】
  1. AkariOCR.sln を開き、ツールバーが「Debug」「x64」になっていることを確認
  2. ソリューションエクスプローラーで「OCR」を右クリック →「スタートアップ プロジェクトに設定」
  3. Ctrl + F5 で起動

【配布用の作成（Release）】
  1. 以前に作った dist フォルダーがあれば、手で削除しておく（古いファイルが混ざらないように）
  2. ツールバーを「Release」「x64」に切り替える
  3. 「ビルド」→「ソリューションのリビルド」
  4. 出力ウィンドウに「配布用フォルダーを作成しました」と表示される
  5. dist\AkariOCR\ フォルダーができている。これが配布物（model・config フォルダーも入る。AkariOCR.pdb は除かれる）
