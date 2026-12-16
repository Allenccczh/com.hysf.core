using System;
using UnityEngine;

namespace Core.Common.Storage
{
    internal interface ILocalStorage
    {
        void setInt(string key, int value);
        int getInt(string key);
        void setFloat(string key, float value);
        float getFloat(string key);
        void setString(string key, string value);
        string getString(string key);
        bool hasKey(string key);
        void deleteKey(string key);
    }

    /// <summary>
    /// 为业务层封装少量基础类型本地存储；仅适用于非敏感、无需防篡改的数据。
    /// 调用方应在 Unity 主线程使用，并为同一个键始终使用相同的数据类型。
    /// </summary>
    public static class LocalStorage
    {
        internal static ILocalStorage storage { get; set; } = new UnityStorage();

        private sealed class UnityStorage : ILocalStorage
        {
            public void setInt(string key, int value)
            {
                PlayerPrefs.SetInt(key, value);
                PlayerPrefs.Save();
            }

            public void setFloat(string key, float value)
            {
                PlayerPrefs.SetFloat(key, value);
                PlayerPrefs.Save();
            }

            public void setString(string key, string value)
            {
                PlayerPrefs.SetString(key, value);
                PlayerPrefs.Save();
            }

            public void deleteKey(string key)
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }

            public int getInt(string key) => PlayerPrefs.GetInt(key);
            public float getFloat(string key) => PlayerPrefs.GetFloat(key);
            public string getString(string key) => PlayerPrefs.GetString(key);
            public bool hasKey(string key) => PlayerPrefs.HasKey(key);
        }

        /// <summary>保存一个整数。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的整数。</param>
        public static void SetInt(string key, int value)
        {
            ValidateKey(key);
            storage.setInt(key, value);
        }

        /// <summary>读取指定键保存的整数。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回保存的整数；键不存在时返回 <see langword="null"/>。</returns>
        public static int? GetInt(string key)
        {
            ValidateKey(key);
            return storage.hasKey(key) ? storage.getInt(key) : (int?)null;
        }

        /// <summary>保存一个单精度浮点数。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的单精度浮点数。</param>
        public static void SetFloat(string key, float value)
        {
            ValidateKey(key);
            storage.setFloat(key, value);
        }

        /// <summary>读取指定键保存的单精度浮点数。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回保存的单精度浮点数；键不存在时返回 <see langword="null"/>。</returns>
        public static float? GetFloat(string key)
        {
            ValidateKey(key);
            return storage.hasKey(key) ? storage.getFloat(key) : (float?)null;
        }

        /// <summary>保存一个字符串，允许为空字符串。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的字符串；不能为 <see langword="null"/>，但允许为空字符串。</param>
        public static void SetString(string key, string value)
        {
            ValidateKey(key);
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            storage.setString(key, value);
        }

        /// <summary>读取指定键保存的字符串。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回保存的字符串；键不存在时返回 <see langword="null"/>。</returns>
        public static string GetString(string key)
        {
            ValidateKey(key);
            return storage.hasKey(key) ? storage.getString(key) : null;
        }

        /// <summary>以整数 1 或 0 保存布尔值。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的布尔值；<see langword="true"/> 写为 1，<see langword="false"/> 写为 0。</param>
        public static void SetBool(string key, bool value)
        {
            SetInt(key, value ? 1 : 0);
        }

        /// <summary>读取指定键以整数保存的布尔值，非零整数按 <see langword="true"/> 处理。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回对应布尔值；键不存在时返回 <see langword="null"/>。</returns>
        public static bool? GetBool(string key)
        {
            int? value = GetInt(key);
            return value.HasValue ? value.Value != 0 : (bool?)null;
        }

        /// <summary>判断指定键是否已经存在于本地存储。</summary>
        /// <param name="key">要查询的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回 <see langword="true"/>；否则返回 <see langword="false"/>。</returns>
        public static bool HasKey(string key)
        {
            ValidateKey(key);
            return storage.hasKey(key);
        }

        /// <summary>删除指定键，键不存在时不报错。</summary>
        /// <param name="key">要删除的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        public static void DeleteKey(string key)
        {
            ValidateKey(key);
            storage.deleteKey(key);
        }

        /// <summary>验证业务存储键不会产生不可识别的空键。</summary>
        /// <param name="key">要验证的业务存储键。</param>
        /// <exception cref="ArgumentNullException">键为 <see langword="null"/> 时抛出。</exception>
        /// <exception cref="ArgumentException">键为空字符串或只包含空白时抛出。</exception>
        private static void ValidateKey(string key)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException(
                    "Local storage key cannot be empty or whitespace.",
                    nameof(key));
            }
        }
    }
}
