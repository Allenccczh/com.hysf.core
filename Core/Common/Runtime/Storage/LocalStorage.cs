using System;
using UnityEngine;

namespace Core.Common.Storage
{
    /// <summary>
    /// 为业务层封装 Unity PlayerPrefs 的少量基础类型本地存储；仅适用于非敏感、无需防篡改的数据。
    /// 调用方应在 Unity 主线程使用，并为同一个键始终使用相同的数据类型。
    /// </summary>
    public static class LocalStorage
    {
        /// <summary>保存一个整数，并立即把 PlayerPrefs 的待写入数据同步到本地存储。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的整数。</param>
        public static void SetInt(string key, int value)
        {
            ValidateKey(key);
            PlayerPrefs.SetInt(key, value);
            PlayerPrefs.Save();
        }

        /// <summary>读取指定键保存的整数。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回保存的整数；键不存在时返回 <see langword="null"/>。</returns>
        public static int? GetInt(string key)
        {
            ValidateKey(key);
            return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : (int?)null;
        }

        /// <summary>保存一个单精度浮点数，并立即把 PlayerPrefs 的待写入数据同步到本地存储。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的单精度浮点数。</param>
        public static void SetFloat(string key, float value)
        {
            ValidateKey(key);
            PlayerPrefs.SetFloat(key, value);
            PlayerPrefs.Save();
        }

        /// <summary>读取指定键保存的单精度浮点数。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回保存的单精度浮点数；键不存在时返回 <see langword="null"/>。</returns>
        public static float? GetFloat(string key)
        {
            ValidateKey(key);
            return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetFloat(key) : (float?)null;
        }

        /// <summary>保存一个非空字符串，并立即把 PlayerPrefs 的待写入数据同步到本地存储。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的字符串；不能为 <see langword="null"/>，但允许为空字符串。</param>
        public static void SetString(string key, string value)
        {
            ValidateKey(key);
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        /// <summary>读取指定键保存的字符串。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回保存的字符串；键不存在时返回 <see langword="null"/>。</returns>
        public static string GetString(string key)
        {
            ValidateKey(key);
            return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
        }

        /// <summary>以整数 1 或 0 保存布尔值，并立即把 PlayerPrefs 的待写入数据同步到本地存储。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <param name="value">要保存的布尔值；<see langword="true"/> 写为 1，<see langword="false"/> 写为 0。</param>
        public static void SetBool(string key, bool value)
        {
            ValidateKey(key);
            PlayerPrefs.SetInt(key, value ? 1 : 0);
            PlayerPrefs.Save();
        }

        /// <summary>读取指定键以整数保存的布尔值，非零整数按 <see langword="true"/> 处理。</summary>
        /// <param name="key">数据使用的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回对应布尔值；键不存在时返回 <see langword="null"/>。</returns>
        public static bool? GetBool(string key)
        {
            ValidateKey(key);
            return PlayerPrefs.HasKey(key)
                ? PlayerPrefs.GetInt(key) != 0
                : (bool?)null;
        }

        /// <summary>判断指定键是否已经存在于 PlayerPrefs。</summary>
        /// <param name="key">要查询的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        /// <returns>键存在时返回 <see langword="true"/>；否则返回 <see langword="false"/>。</returns>
        public static bool HasKey(string key)
        {
            ValidateKey(key);
            return PlayerPrefs.HasKey(key);
        }

        /// <summary>删除指定键，并立即把 PlayerPrefs 的待写入数据同步到本地存储；键不存在时不报错。</summary>
        /// <param name="key">要删除的稳定键名；不能为 <see langword="null"/>、空字符串或只包含空白。</param>
        public static void DeleteKey(string key)
        {
            ValidateKey(key);
            PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        /// <summary>验证业务存储键可以直接传递给 PlayerPrefs，且不会产生不可识别的空键。</summary>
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
