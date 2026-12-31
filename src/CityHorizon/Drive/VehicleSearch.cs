using System;
using System.Collections.Generic;
using System.Text;

namespace CityHorizon
{
    /// <summary>
    /// Garage vehicle search index. The game disables OS IME input globally, so in addition to
    /// the original Chinese/English substring search this builds a compact pinyin index
    /// (full syllables and initials) for every Chinese display name. Typing "jiaoche" / "jc",
    /// "ditie 03" / "dt03" or plain English all work with an ordinary alphanumeric keyboard.
    /// All keys are prepared once when the vehicle catalog is built; matching allocates nothing
    /// beyond the per-query token strings.
    /// </summary>
    public static class VehicleSearch
    {
        // Every Chinese character used by VehicleNames.ToZh() (plus its comment vocabulary).
        // Kept as a small curated table so polyphonic characters use the reading that applies
        // to vehicle names (长 = chang in 长编组, 校 = xiao in 校车, 转 = zhuan in 转运, ...).
        private static readonly Dictionary<char, string> PinyinMap = new Dictionary<char, string>
        {
            { '巴', "ba" }, { '板', "ban" }, { '背', "bei" }, { '编', "bian" }, { '饼', "bing" },
            { '步', "bu" }, { '层', "ceng" }, { '车', "che" }, { '城', "cheng" }, { '程', "cheng" },
            { '虫', "chong" }, { '代', "dai" }, { '单', "dan" }, { '道', "dao" }, { '地', "di" },
            { '典', "dian" }, { '电', "dian" }, { '动', "dong" }, { '嘟', "du" }, { '短', "duan" },
            { '防', "fang" }, { '服', "fu" }, { '个', "ge" }, { '工', "gong" }, { '公', "gong" },
            { '狗', "gou" }, { '罐', "guan" }, { '轨', "gui" }, { '护', "hu" }, { '货', "huo" },
            { '圾', "ji" }, { '机', "ji" }, { '集', "ji" }, { '际', "ji" }, { '交', "jiao" },
            { '铰', "jiao" }, { '轿', "jiao" }, { '接', "jie" }, { '经', "jing" }, { '警', "jing" },
            { '救', "jiu" }, { '卡', "ka" }, { '矿', "kuang" }, { '垃', "la" }, { '拉', "la" },
            { '缆', "lan" }, { '辆', "liang" }, { '列', "lie" }, { '林', "lin" }, { '灵', "ling" },
            { '露', "lu" }, { '旅', "lv" }, { '跑', "pao" }, { '喷', "pen" }, { '汽', "qi" },
            { '轻', "qing" }, { '驱', "qu" }, { '圈', "quan" }, { '热', "re" }, { '人', "ren" },
            { '杀', "sha" }, { '石', "shi" }, { '士', "shi" }, { '式', "shi" }, { '收', "shou" },
            { '双', "shuang" }, { '四', "si" }, { '踏', "ta" }, { '甜', "tian" }, { '铁', "tie" },
            { '头', "tou" }, { '拖', "tuo" }, { '无', "wu" }, { '务', "wu" }, { '雾', "wu" },
            { '掀', "xian" }, { '馅', "xian" }, { '厢', "xiang" }, { '消', "xiao" }, { '小', "xiao" },
            { '校', "xiao" }, { '行', "xing" }, { '型', "xing" }, { '野', "ye" }, { '业', "ye" },
            { '营', "ying" }, { '油', "you" }, { '有', "you" }, { '鱼', "yu" }, { '与', "yu" },
            { '越', "yue" }, { '运', "yun" }, { '长', "chang" }, { '蒸', "zheng" }, { '转', "zhuan" },
            { '自', "zi" }, { '组', "zu" }
        };

        private static readonly char[] TokenSeparators = { ' ', '\t', '\r', '\n' };

        public static void Prepare(VehicleEntry e)
        {
            if (e == null) return;
            string zh = e.DisplayNameZh ?? "";
            string en = e.DisplayName ?? "";
            if (!string.IsNullOrEmpty(e.PrefabName)
                && !string.Equals(e.PrefabName, en, StringComparison.OrdinalIgnoreCase))
                en = en.Length > 0 ? en + " " + e.PrefabName : e.PrefabName;
            e.SearchZh = Compact(zh);
            e.SearchEn = Compact(en);

            string full;
            string initials;
            BuildPinyin(zh, out full, out initials);
            e.SearchPinyin = full;
            // "旅" is the only ü syllable in the catalog; accept both lv and lu spellings.
            e.SearchPinyinAlt = full.IndexOf("lv", StringComparison.Ordinal) >= 0
                ? full.Replace("lv", "lu")
                : full;
            e.SearchInitials = initials;
        }

        public static bool Matches(VehicleEntry e, string query)
        {
            if (e == null) return false;
            if (string.IsNullOrEmpty(query)) return true;
            if (e.SearchZh == null || e.SearchEn == null || e.SearchPinyin == null
                || e.SearchInitials == null)
            {
                Prepare(e);
            }

            string norm = Normalize(query);
            if (norm.Length == 0) return true;

            string[] tokens = norm.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
            bool hadToken = false;
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = Compact(tokens[i]);
                if (token.Length == 0) continue;
                hadToken = true;
                if (!TokenMatches(e, token)) return false;
            }
            // A query consisting only of spaces matches everything (same as the old Trim rule);
            // punctuation-only input matches nothing.
            return hadToken || norm.Trim().Length == 0;
        }

        private static bool TokenMatches(VehicleEntry e, string token)
        {
            if (Has(e.SearchZh, token) || Has(e.SearchEn, token)
                || Has(e.SearchPinyin, token) || Has(e.SearchPinyinAlt, token)
                || Has(e.SearchInitials, token))
                return true;

            // Mixed letter/digit or CJK/digit tokens ("ditie03", "dt03", "地铁03"): each run
            // must appear in order, not necessarily adjacent (words like 列车 sit in between).
            return OrderedRuns(e.SearchZh, token)
                || OrderedRuns(e.SearchEn, token)
                || OrderedRuns(e.SearchPinyin, token)
                || OrderedRuns(e.SearchPinyinAlt, token)
                || OrderedRuns(e.SearchInitials, token);
        }

        private static bool Has(string key, string token)
        {
            return !string.IsNullOrEmpty(key)
                && key.IndexOf(token, StringComparison.Ordinal) >= 0;
        }

        private static bool OrderedRuns(string key, string token)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(token)) return false;
            int pos = 0;
            int i = 0;
            while (i < token.Length)
            {
                int kind = RunKind(token[i]);
                int j = i + 1;
                while (j < token.Length && RunKind(token[j]) == kind) j++;
                int len = j - i;
                int idx = key.IndexOf(token.Substring(i, len), pos, StringComparison.Ordinal);
                if (idx < 0) return false;
                pos = idx + len;
                i = j;
            }
            return true;
        }

        private static int RunKind(char c)
        {
            if (c >= '0' && c <= '9') return 0;
            if (c >= 'a' && c <= 'z') return 1;
            return 2;
        }

        private static void BuildPinyin(string zh, out string full, out string initials)
        {
            StringBuilder f = new StringBuilder(zh.Length * 3);
            StringBuilder ini = new StringBuilder(zh.Length);
            for (int i = 0; i < zh.Length; i++)
            {
                char c = zh[i];
                string py;
                if (PinyinMap.TryGetValue(c, out py))
                {
                    f.Append(py);
                    ini.Append(py[0]);
                    continue;
                }
                char lower = char.ToLowerInvariant(c);
                if ((lower >= '0' && lower <= '9') || (lower >= 'a' && lower <= 'z'))
                {
                    f.Append(lower);
                    ini.Append(lower);
                }
            }
            full = f.ToString();
            initials = ini.ToString();
        }

        private static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '\uFF10' && c <= '\uFF19')
                    c = (char)('0' + (c - '\uFF10'));
                else if (c >= '\uFF21' && c <= '\uFF3A')
                    c = (char)('a' + (c - '\uFF21'));
                else if (c >= '\uFF41' && c <= '\uFF5A')
                    c = (char)('a' + (c - '\uFF41'));
                else if (c == '\u3000')
                    c = ' ';
                else
                    c = char.ToLowerInvariant(c);
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static string Compact(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
    }
}
