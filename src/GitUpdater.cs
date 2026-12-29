using System;
using System.Diagnostics;
using System.IO;

namespace GPTResetWidget
{
    public sealed class GitUpdateCheckResult
    {
        public bool Available { get; set; }
        public bool Succeeded { get; set; }
        public string LocalHash { get; set; }
        public string RemoteHash { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// 연결된 Git 원격 저장소(origin)의 최신 커밋을 확인하고,
    /// 새 버전이 있으면 update.bat을 통해 자동 pull -> 재빌드 -> 재실행합니다.
    /// </summary>
    public static class GitUpdater
    {
        public static string ResolveProjectRoot()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string current = exeDir;
            for (int i = 0; i < 4 && !string.IsNullOrEmpty(current); i++)
            {
                if (Directory.Exists(Path.Combine(current, ".git")) &&
                    File.Exists(Path.Combine(current, "update.bat")))
                {
                    return current;
                }
                DirectoryInfo parent = Directory.GetParent(current.TrimEnd('\\', '/'));
                current = parent != null ? parent.FullName : null;
            }
            return null;
        }

        public static GitUpdateCheckResult CheckForUpdate()
        {
            var result = new GitUpdateCheckResult();
            string root = ResolveProjectRoot();
            if (string.IsNullOrEmpty(root))
            {
                result.Message = "Git 저장소 또는 update.bat을 찾을 수 없습니다.";
                return result;
            }

            string remoteOut;
            if (!RunGit(root, "remote get-url origin", 8000, out remoteOut) || string.IsNullOrWhiteSpace(remoteOut))
            {
                result.Message = "origin 원격 저장소가 연결되어 있지 않습니다.";
                return result;
            }

            string fetchOut;
            if (!RunGit(root, "fetch origin --quiet", 15000, out fetchOut))
            {
                result.Message = "원격 저장소 조회 실패 (오프라인 또는 인증 필요)";
                return result;
            }

            string localRev, remoteRev;
            if (!RunGit(root, "rev-parse HEAD", 5000, out localRev) ||
                !RunGit(root, "rev-parse @{u}", 5000, out remoteRev))
            {
                result.Succeeded = true;
                result.Message = "추적 중인 원격 브랜치가 없습니다.";
                return result;
            }

            localRev = localRev.Trim();
            remoteRev = remoteRev.Trim();
            result.Succeeded = true;
            result.LocalHash = localRev.Length >= 7 ? localRev.Substring(0, 7) : localRev;
            result.RemoteHash = remoteRev.Length >= 7 ? remoteRev.Substring(0, 7) : remoteRev;

            if (!string.Equals(localRev, remoteRev, StringComparison.OrdinalIgnoreCase))
            {
                result.Available = true;
                result.Message = string.Format("새 업데이트 발견 ({0} → {1})", result.LocalHash, result.RemoteHash);
            }
            else
            {
                result.Available = false;
                result.Message = "이미 최신 버전입니다 (" + result.LocalHash + ")";
            }

            return result;
        }

        public static bool LaunchSelfUpdate()
        {
            string root = ResolveProjectRoot();
            if (string.IsNullOrEmpty(root))
                return false;

            string batPath = Path.Combine(root, "update.bat");
            if (!File.Exists(batPath))
                return false;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c \"\"" + batPath + "\"\"",
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool RunGit(string workingDir, string args, int timeoutMs, out string stdout)
        {
            stdout = "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = args,
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    stdout = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    return p.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
