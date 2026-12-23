using UnityEngine;

namespace CityHorizon
{
    public static class I18n
    {
        public static bool IsChinese
        {
            get
            {
                int lang = ModSettings.Current.Language;
                if (lang == 1) return true;
                if (lang == 2) return false;
                SystemLanguage l = Application.systemLanguage;
                return l == SystemLanguage.Chinese || l == SystemLanguage.ChineseSimplified || l == SystemLanguage.ChineseTraditional;
            }
        }

        public static string T(string zh, string en)
        {
            return IsChinese ? zh : en;
        }
    }
}