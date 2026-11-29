using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using OcrApp.Ocr;

namespace OcrApp.Diagnostics
{
    /// <summary>診断用の環境情報（文書の本文は含めない）。</summary>
    public static class EnvironmentInfo
    {
        public static string Collect(string baseDirectory)
        {
            var sb = new StringBuilder();
            Assembly asm = Assembly.GetExecutingAssembly();

            sb.AppendLine($"実行日時：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"プログラム：{asm.GetName().Name} {asm.GetName().Version}");
            sb.AppendLine($"OS：{GetWindowsVersion()}");
            sb.AppendLine($"64ビットOS：{YesNo(Environment.Is64BitOperatingSystem)}　64ビットプロセス：{YesNo(Environment.Is64BitProcess)}");
            sb.AppendLine($".NET Framework：{GetFrameworkVersion()}");
            sb.AppendLine($"フォルダー：{baseDirectory}");
            sb.AppendLine("モデルと設定のファイル（NDLOCR-Lite）：");

            var files = OcrEngine.ListModelFiles(baseDirectory);
            if (files.Count == 0)
            {
                sb.AppendLine("  見つかりません（model と config のフォルダーを確認してください）");
            }
            foreach (string path in files)
            {
                sb.AppendLine("  " + DescribeFile(path));
            }

            return sb.ToString().TrimEnd();
        }

        private static string YesNo(bool value) => value ? "はい" : "いいえ";

        private static string GetWindowsVersion()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key == null)
                    {
                        return Environment.OSVersion.VersionString;
                    }

                    string build = key.GetValue("CurrentBuild") as string ?? "?";
                    object ubr = key.GetValue("UBR");
                    string display = key.GetValue("DisplayVersion") as string ?? "";
                    string name = int.TryParse(build, out int b) && b >= 22000 ? "Windows 11" : "Windows";
                    return $"{name} {display}（ビルド {build}.{ubr}）".Trim();
                }
            }
            catch (Exception ex)
            {
                return "取得失敗：" + ex.Message;
            }
        }

        private static string GetFrameworkVersion()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    object release = key?.GetValue("Release");
                    string version = key?.GetValue("Version") as string;
                    return $"{version ?? "?"}（Release {release ?? "?"}、CLR {Environment.Version}）";
                }
            }
            catch (Exception ex)
            {
                return "取得失敗：" + ex.Message;
            }
        }

        private static string DescribeFile(string path)
        {
            string name = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                return $"{name}：見つかりません";
            }

            try
            {
                var info = new FileInfo(path);
                string version = FileVersionInfo.GetVersionInfo(path).FileVersion;
                string versionText = string.IsNullOrEmpty(version) ? "" : $"　バージョン {version}";
                return $"{name}：{info.Length:#,0} バイト{versionText}　SHA-256 {ComputeSha256(path)}";
            }
            catch (Exception ex)
            {
                return $"{name}：情報の取得に失敗（{ex.Message}）";
            }
        }

        private static string ComputeSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            }
        }
    }
}
