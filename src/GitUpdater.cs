using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace GPTResetWidget
{
    public sealed class GitUpdateCheckResult
    {
        public bool Available { get; set; }
        public bool Succeeded { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string DownloadUrl { get; set; }
        public string Message { get; set; }
    }

    public static class GitUpdater
    {
        public const string CurrentVersion = "1.4.2";
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/Honeybear-KR/GPTResetWiget/releases/latest";
        private const string UserAgent = "GPTResetWidget/" + CurrentVersion;
        private const int TimeoutMs = 15000;

        public static GitUpdateCheckResult CheckForUpdate()
        {
            var result = new GitUpdateCheckResult { CurrentVersion = CurrentVersion };
            string json;
            int statusCode;

            if (!TryGetString(LatestReleaseApiUrl, out json, out statusCode))
            {
                if (statusCode == 404)
                {
                    result.Succeeded = true;
                    result.Message = "아직 게시된 릴리즈가 없습니다 (현재 v" + CurrentVersion + ")";
                    return result;
                }
                result.Message = "릴리즈 확인 실패 (네트워크 또는 API 제한)";
                return result;
            }

            Dictionary<string, object> release;
            try { release = MiniJson.AsDict(MiniJson.Parse(json)); }
            catch { result.Message = "릴리즈 정보 파싱 실패"; return result; }
            if (release == null) { result.Message = "릴리즈 응답이 비어 있습니다."; return result; }

            string tagName = MiniJson.GetString(release, "tag_name") ?? "";
            string normalizedLatest = tagName.Trim().TrimStart('v', 'V');
            result.LatestVersion = normalizedLatest;

            Version currentVer, latestVer;
            if (!TryParseVersion(CurrentVersion, out currentVer) || !TryParseVersion(normalizedLatest, out latestVer))
            {
                result.Succeeded = true;
                result.Message = "버전 형식을 비교할 수 없습니다 (" + tagName + ")";
                return result;
            }

            result.Succeeded = true;
            if (latestVer <= currentVer)
            {
                result.Message = "이미 최신 버전입니다 (v" + CurrentVersion + ")";
                return result;
            }

            string downloadUrl = null;
            object assetsObj;
            if (release.TryGetValue("assets", out assetsObj))
            {
                var assets = MiniJson.AsList(assetsObj);
                if (assets != null)
                {
                    foreach (object item in assets)
                    {
                        var asset = MiniJson.AsDict(item);
                        if (asset == null) continue;
                        string name = MiniJson.GetString(asset, "name") ?? "";
                        string url = MiniJson.GetString(asset, "browser_download_url") ?? "";
                        if (string.IsNullOrEmpty(url)) continue;

                        if (name.Equals("GPTResetWidget.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            downloadUrl = url;
                            break;
                        }
                        if (downloadUrl == null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            downloadUrl = url;
                    }
                }
            }

            if (string.IsNullOrEmpty(downloadUrl))
            {
                result.Message = "새 버전(v" + normalizedLatest + ")에 실행 파일 에셋이 없습니다.";
                return result;
            }

            result.Available = true;
            result.DownloadUrl = downloadUrl;
            result.Message = string.Format("새 버전 발견 (v{0} → v{1})", CurrentVersion, normalizedLatest);
            return result;
        }

        public static bool DownloadAndApplyUpdate(string downloadUrl, out string errorMessage)
        {
            errorMessage = "";
            if (string.IsNullOrWhiteSpace(downloadUrl)) { errorMessage = "다운로드 URL이 비어 있습니다."; return false; }

            string currentExePath = Process.GetCurrentProcess().MainModule.FileName;
            string currentDir = Path.GetDirectoryName(currentExePath);
            string tempNewExe = Path.Combine(Path.GetTempPath(), "GPTResetWidget_update.exe");
            string updaterScript = Path.Combine(Path.GetTempPath(), "gpt_reset_apply_update.cmd");

            try
            {
                var req = (HttpWebRequest)WebRequest.Create(downloadUrl);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.AllowAutoRedirect = true;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 30000;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var input = resp.GetResponseStream())
                using (var output = new FileStream(tempNewExe, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    if (input == null) { errorMessage = "다운로드 스트림을 열 수 없습니다."; return false; }
                    input.CopyTo(output);
                }

                // PE(MZ) 시그니처 및 크기 검증
                var fi = new FileInfo(tempNewExe);
                if (!fi.Exists || fi.Length < 10240)
                {
                    errorMessage = "다운로드된 파일 크기가 비정상적입니다.";
                    TryDelete(tempNewExe);
                    return false;
                }
                using (var fs = new FileStream(tempNewExe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.ReadByte() != 0x4D || fs.ReadByte() != 0x5A)
                    {
                        errorMessage = "유효한 Windows 실행 파일(.exe)이 아닙니다.";
                        TryDelete(tempNewExe);
                        return false;
                    }
                }

                int pid = Process.GetCurrentProcess().Id;
                string logFile = Path.Combine(Path.GetTempPath(), "gpt_reset_update.log");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("setlocal");
                sb.AppendLine("set \"PID=" + pid + "\"");
                sb.AppendLine("set \"SRC=" + tempNewExe + "\"");
                sb.AppendLine("set \"DST=" + currentExePath + "\"");
                sb.AppendLine("set \"WDIR=" + currentDir + "\"");
                sb.AppendLine("set \"LOG=" + logFile + "\"");
                sb.AppendLine("echo [%DATE% %TIME%] Updater started for PID %PID% > \"%LOG%\"");
                sb.AppendLine("set /a WAIT_TRIES=0");
                sb.AppendLine(":waitloop");
                sb.AppendLine("tasklist /FI \"PID eq %PID%\" 2>NUL | find \"%PID%\" >NUL");
                sb.AppendLine("if not errorlevel 1 (");
                sb.AppendLine("  set /a WAIT_TRIES+=1");
                sb.AppendLine("  if %WAIT_TRIES% GEQ 20 taskkill /F /PID %PID% >NUL 2>&1");
                sb.AppendLine("  ping -n 2 127.0.0.1 >NUL");
                sb.AppendLine("  goto waitloop");
                sb.AppendLine(")");
                sb.AppendLine("set /a COPY_TRIES=0");
                sb.AppendLine(":copyloop");
                sb.AppendLine("copy /y \"%SRC%\" \"%DST%\" >NUL 2>> \"%LOG%\"");
                sb.AppendLine("if errorlevel 1 (");
                sb.AppendLine("  set /a COPY_TRIES+=1");
                sb.AppendLine("  if %COPY_TRIES% LSS 10 (");
                sb.AppendLine("    ping -n 2 127.0.0.1 >NUL");
                sb.AppendLine("    goto copyloop");
                sb.AppendLine("  )");
                sb.AppendLine("  echo [%DATE% %TIME%] Copy failed after retries >> \"%LOG%\"");
                sb.AppendLine("  goto finish");
                sb.AppendLine(")");
                sb.AppendLine("echo [%DATE% %TIME%] Copy succeeded >> \"%LOG%\"");
                sb.AppendLine("del /f /q \"%SRC%\" >NUL 2>&1");
                sb.AppendLine(":finish");
                sb.AppendLine("start \"\" /D \"%WDIR%\" \"%DST%\"");
                sb.AppendLine("del /f /q \"%~f0\" >NUL 2>&1");
                sb.AppendLine("endlocal");

                File.WriteAllText(updaterScript, sb.ToString(), Encoding.Default);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c \"\"" + updaterScript + "\"\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                TryDelete(tempNewExe);
                return false;
            }
        }

        private static bool TryGetString(string url, out string body, out int statusCode)
        {
            body = "";
            statusCode = 0;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.Accept = "application/vnd.github+json";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                {
                    statusCode = (int)resp.StatusCode;
                    if (stream == null) return false;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        body = reader.ReadToEnd();
                        return true;
                    }
                }
            }
            catch (WebException wex)
            {
                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null) statusCode = (int)errResp.StatusCode;
                return false;
            }
            catch { return false; }
        }

        private static bool TryParseVersion(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string clean = raw.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOf('-');
            if (dash > 0) clean = clean.Substring(0, dash);
            return Version.TryParse(clean, out version);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
