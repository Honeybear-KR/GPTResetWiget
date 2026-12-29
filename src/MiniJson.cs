using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GPTResetWidget
{
    /// <summary>
    /// 외부 패키지(Newtonsoft.Json 등) 없이 메모리 사용을 최소화하기 위한
    /// 초경량 재귀 하강 JSON 파서입니다.
    /// </summary>
    public static class MiniJson
    {
        private static readonly Regex TrailingTzRegex = new Regex(
            @"\s+(PST|PDT|PT|EST|EDT|CST|CDT|UTC|GMT|KST|JST)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ExplicitOffsetRegex = new Regex(
            @"(?:Z|[+-]\d{2}:?\d{2})\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static object Parse(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;

            int index = 0;
            SkipWhitespace(json, ref index);
            return ParseValue(json, ref index);
        }

        public static Dictionary<string, object> AsDict(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static List<object> AsList(object value)
        {
            return value as List<object>;
        }

        public static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
                return null;
            return Convert.ToString(dict[key], CultureInfo.InvariantCulture);
        }

        public static int? GetInt(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null)
                return null;

            object raw = dict[key];
            if (raw is double)
                return (int)Math.Round((double)raw);

            int parsed;
            if (int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out parsed))
                return parsed;

            return null;
        }

        /// <summary>
        /// ISO-8601(Z, ±HH:mm) 또는 시간대 약어(PST, PDT, UTC, KST 등)가 포함된
        /// 날짜 문자열을 기준 시간대에 맞게 UTC DateTime으로 변환합니다.
        /// 시간대 정보가 전혀 없는 문자열은 안전을 위해 null 반환하지 않고 assumeUtc일 때만 UTC 처리합니다.
        /// </summary>
        public static DateTime? ParseIsoUtc(string raw, bool assumeUtcIfNoZone = false)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string trimmed = raw.Trim();

            // 1) 명시적 ISO 오프셋 (예: 2026-12-27T22:49:00Z, 2026-12-27T14:49:00-08:00)
            if (ExplicitOffsetRegex.IsMatch(trimmed))
            {
                DateTimeOffset dto;
                if (DateTimeOffset.TryParse(
                    trimmed,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out dto))
                {
                    return DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
                }
            }

            // 2) 뒤에 시간대 약어가 붙은 형식 (예: "2026-12-27 14:49 PST")
            Match tzMatch = TrailingTzRegex.Match(trimmed);
            if (tzMatch.Success)
            {
                string tzCode = tzMatch.Groups[1].Value.ToUpperInvariant();
                string datePart = trimmed.Substring(0, tzMatch.Index).Trim();
                DateTime localDt;
                if (DateTime.TryParse(datePart, CultureInfo.InvariantCulture, DateTimeStyles.None, out localDt))
                {
                    TimeSpan offset = ScheduleParser.GetTimeZoneOffset(tzCode, DateTime.SpecifyKind(localDt, DateTimeKind.Utc));
                    return DateTime.SpecifyKind(localDt - offset, DateTimeKind.Utc);
                }
            }

            // 3) 오프셋 없는 문자열: 명시적으로 UTC 가정 허용 시에만 파싱
            if (assumeUtcIfNoZone)
            {
                DateTimeOffset dto;
                if (DateTimeOffset.TryParse(
                    trimmed,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out dto))
                {
                    return DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
                }
            }

            return null;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;

            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' && MatchLiteral(s, ref i, "true")) return true;
            if (c == 'f' && MatchLiteral(s, ref i, "false")) return false;
            if (c == 'n' && MatchLiteral(s, ref i, "null")) return null;
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++; // '{'
            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == '}')
                {
                    i++;
                    break;
                }

                string key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ':') i++;

                object value = ParseValue(s, ref i);
                if (key != null)
                    dict[key] = value;

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') i++;
            }
            return dict;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // '['
            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == ']')
                {
                    i++;
                    break;
                }

                list.Add(ParseValue(s, ref i));

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') i++;
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length || s[i] != '"') return null;
            i++; // '"'

            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                string hex = s.Substring(i, 4);
                                int code;
                                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                    i++;
                else
                    break;
            }

            string token = s.Substring(start, i - start);
            double result;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                return result;
            return 0.0;
        }

        private static bool MatchLiteral(string s, ref int i, string literal)
        {
            if (i + literal.Length > s.Length) return false;
            if (string.CompareOrdinal(s, i, literal, 0, literal.Length) == 0)
            {
                i += literal.Length;
                return true;
            }
            return false;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    i++;
                else
                    break;
            }
        }
    }
}
