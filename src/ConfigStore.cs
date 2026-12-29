using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace GPTResetWidget
{
    /// <summary>
    /// 위젯 위치, 항상 위 옵션, 수동 지정 예정 시각을
    /// %APPDATA%\GPTResetWidget\config.ini 에 저장/복원합니다.
    /// </summary>
    public static class ConfigStore
    {
        private static string ConfigDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GPTResetWidget");
            }
        }

        private static string ConfigPath
        {
            get { return Path.Combine(ConfigDir, "config.ini"); }
        }

        public static AppConfig Load()
        {
            var cfg = new AppConfig();
            try
            {
                if (!File.Exists(ConfigPath))
                    return cfg;

                string[] lines = File.ReadAllLines(ConfigPath, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";"))
                        continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();

                    int intVal;
                    bool boolVal;
                    switch (key)
                    {
                        case "window_x":
                            if (int.TryParse(val, out intVal))
                            {
                                cfg.WindowX = intVal;
                                cfg.HasSavedPosition = true;
                            }
                            break;
                        case "window_y":
                            if (int.TryParse(val, out intVal))
                            {
                                cfg.WindowY = intVal;
                                cfg.HasSavedPosition = true;
                            }
                            break;
                        case "always_on_top":
                            if (bool.TryParse(val, out boolVal))
                                cfg.AlwaysOnTop = boolVal;
                            break;
                        case "poll_interval_seconds":
                            if (int.TryParse(val, out intVal) && intVal >= 60)
                                cfg.PollIntervalSeconds = intVal;
                            break;
                        case "manual_reset_utc":
                            if (!string.IsNullOrEmpty(val))
                            {
                                DateTime? dt = MiniJson.ParseIsoUtc(val);
                                if (dt.HasValue && dt.Value > DateTime.UtcNow)
                                    cfg.ManualResetUtc = dt.Value;
                            }
                            break;
                    }
                }
            }
            catch
            {
                // 설정 파일 손상 시 기본값으로 안전하게 시작
            }

            return cfg;
        }

        public static void Save(AppConfig cfg)
        {
            if (cfg == null) return;
            try
            {
                if (!Directory.Exists(ConfigDir))
                    Directory.CreateDirectory(ConfigDir);

                var sb = new StringBuilder();
                sb.AppendLine("# GPTResetWidget configuration");
                if (cfg.HasSavedPosition)
                {
                    sb.AppendLine("window_x=" + cfg.WindowX.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("window_y=" + cfg.WindowY.ToString(CultureInfo.InvariantCulture));
                }
                sb.AppendLine("always_on_top=" + (cfg.AlwaysOnTop ? "true" : "false"));
                sb.AppendLine("poll_interval_seconds=" + cfg.PollIntervalSeconds.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("manual_reset_utc=" + (cfg.ManualResetUtc.HasValue
                    ? cfg.ManualResetUtc.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
                    : ""));

                File.WriteAllText(ConfigPath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 저장 실패 시 앱 동작은 유지
            }
        }
    }
}
