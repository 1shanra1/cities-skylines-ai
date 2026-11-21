using System;
using System.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public sealed class CsaiArguments
    {
        private readonly string[] _words;

        public CsaiArguments(string[] words)
        {
            _words = words;
        }

        public string Text(int position)
        {
            if (position >= _words.Length)
                throw new ArgumentException($"argument {position + 1} is missing");
            return _words[position];
        }

        public string OptionalText(int position)
        {
            return position < _words.Length ? _words[position] : "";
        }

        public float Number(int position)
        {
            string text = Text(position);
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                throw new ArgumentException($"argument {position + 1} should be a number, not '{text}'");
            return number;
        }

        public int Integer(int position)
        {
            string text = Text(position);
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                throw new ArgumentException($"argument {position + 1} should be a whole number, not '{text}'");
            return number;
        }

        public Vector2 Point(int position)
        {
            return new Vector2(Number(position), Number(position + 1));
        }

        public T Choice<T>(int position) where T : struct
        {
            string text = Text(position);
            foreach (T value in Enum.GetValues(typeof(T)))
                if (string.Equals(value.ToString(), text, StringComparison.OrdinalIgnoreCase))
                    return value;
            throw new ArgumentException($"argument {position + 1} should be one of {string.Join(", ", Enum.GetNames(typeof(T)))}, not '{text}'");
        }

        public bool Flag(int position, string whenTrue, string whenFalse)
        {
            string text = Text(position);
            if (text == whenTrue)
                return true;
            if (text == whenFalse)
                return false;
            throw new ArgumentException($"argument {position + 1} should be '{whenTrue}' or '{whenFalse}', not '{text}'");
        }
    }
}
