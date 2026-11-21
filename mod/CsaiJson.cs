using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CitiesSkylinesAI
{
    public static class CsaiJson
    {
        public static string Ok(params object[] keysAndValues)
        {
            return Object(Prepend(keysAndValues, "ok", true));
        }

        public static string Error(string message, params object[] keysAndValues)
        {
            return Object(Prepend(keysAndValues, "ok", false, "error", message));
        }

        private static object[] Prepend(object[] keysAndValues, params object[] first)
        {
            object[] all = new object[first.Length + keysAndValues.Length];
            first.CopyTo(all, 0);
            keysAndValues.CopyTo(all, first.Length);
            return all;
        }

        private static string Object(object[] keysAndValues)
        {
            List<string> fields = new List<string>();
            for (int i = 0; i + 1 < keysAndValues.Length; i += 2)
                fields.Add(Quote((string)keysAndValues[i]) + ":" + Value(keysAndValues[i + 1]));
            return "{" + string.Join(",", fields.ToArray()) + "}";
        }

        private static string Value(object value)
        {
            if (value == null)
                return "null";
            if (value is string text)
                return Quote(text);
            if (value is bool flag)
                return flag ? "true" : "false";
            if (value is string[] items)
                return "[" + string.Join(",", Array.ConvertAll(items, Quote)) + "]";
            if (value is int[] integers)
                return "[" + string.Join(",", Array.ConvertAll(integers, n => n.ToString(CultureInfo.InvariantCulture))) + "]";
            if (value is double number)
                return number.ToString("R", CultureInfo.InvariantCulture);
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string Quote(string text)
        {
            StringBuilder quoted = new StringBuilder("\"");
            foreach (char c in text)
            {
                if (c == '"' || c == '\\')
                    quoted.Append('\\').Append(c);
                else if (c < ' ')
                    quoted.Append("\\u").Append(((int)c).ToString("x4"));
                else
                    quoted.Append(c);
            }
            return quoted.Append('"').ToString();
        }
    }
}
