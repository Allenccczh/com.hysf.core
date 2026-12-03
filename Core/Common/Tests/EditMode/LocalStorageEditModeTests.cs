using System;
using System.Collections.Generic;
using Core.Common.Storage;
using NUnit.Framework;
using UnityEngine;

namespace Core.Common.Tests.EditMode
{
    /// <summary>验证 LocalStorage 的基础类型互操作、缺失值、键管理和输入校验契约。</summary>
    public sealed class LocalStorageEditModeTests
    {
        /// <summary>保存当前测试实例创建的唯一键，供用例结束后清理 PlayerPrefs。</summary>
        private readonly List<string> createdKeys = new List<string>();

        /// <summary>在每个测试结束后删除该用例创建的全部键，避免污染开发者和其他测试的数据。</summary>
        [TearDown]
        public void TearDown()
        {
            for (int index = 0; index < createdKeys.Count; index++)
            {
                PlayerPrefs.DeleteKey(createdKeys[index]);
            }

            PlayerPrefs.Save();
            createdKeys.Clear();
        }

        /// <summary>验证所有受支持类型都能写入底层 PlayerPrefs 并通过 LocalStorage 原样读回。</summary>
        [Test]
        public void SetAndGet_RoundTripsAllSupportedTypes()
        {
            string intKey = CreateKey("int");
            string floatKey = CreateKey("float");
            string stringKey = CreateKey("string");
            string trueKey = CreateKey("bool-true");
            string falseKey = CreateKey("bool-false");

            LocalStorage.SetInt(intKey, 17);
            LocalStorage.SetFloat(floatKey, 12.5f);
            LocalStorage.SetString(stringKey, "stage-3");
            LocalStorage.SetBool(trueKey, true);
            LocalStorage.SetBool(falseKey, false);

            Assert.That(LocalStorage.GetInt(intKey), Is.EqualTo(17));
            Assert.That(LocalStorage.GetFloat(floatKey), Is.EqualTo(12.5f));
            Assert.That(LocalStorage.GetString(stringKey), Is.EqualTo("stage-3"));
            Assert.That(LocalStorage.GetBool(trueKey), Is.True);
            Assert.That(LocalStorage.GetBool(falseKey), Is.False);
            Assert.That(PlayerPrefs.GetInt(intKey), Is.EqualTo(17));
            Assert.That(PlayerPrefs.GetFloat(floatKey), Is.EqualTo(12.5f));
            Assert.That(PlayerPrefs.GetString(stringKey), Is.EqualTo("stage-3"));
            Assert.That(PlayerPrefs.GetInt(trueKey), Is.EqualTo(1));
            Assert.That(PlayerPrefs.GetInt(falseKey), Is.Zero);
        }

        /// <summary>验证 LocalStorage 可以读取业务升级前或其他引擎代码直接写入的 PlayerPrefs 数据。</summary>
        [Test]
        public void Get_ReadsValuesWrittenByPlayerPrefs()
        {
            string intKey = CreateKey("native-int");
            string floatKey = CreateKey("native-float");
            string stringKey = CreateKey("native-string");
            string boolKey = CreateKey("native-bool");
            PlayerPrefs.SetInt(intKey, 29);
            PlayerPrefs.SetFloat(floatKey, 3.25f);
            PlayerPrefs.SetString(stringKey, string.Empty);
            PlayerPrefs.SetInt(boolKey, -1);
            PlayerPrefs.Save();

            Assert.That(LocalStorage.GetInt(intKey), Is.EqualTo(29));
            Assert.That(LocalStorage.GetFloat(floatKey), Is.EqualTo(3.25f));
            Assert.That(LocalStorage.GetString(stringKey), Is.Empty);
            Assert.That(LocalStorage.GetBool(boolKey), Is.True);
        }

        /// <summary>验证同一个不存在的键按每种读取类型访问时都返回 null。</summary>
        [Test]
        public void Get_MissingKeyReturnsNullForEveryType()
        {
            string key = CreateKey("missing");

            Assert.That(LocalStorage.GetInt(key), Is.Null);
            Assert.That(LocalStorage.GetFloat(key), Is.Null);
            Assert.That(LocalStorage.GetString(key), Is.Null);
            Assert.That(LocalStorage.GetBool(key), Is.Null);
        }

        /// <summary>验证键存在性查询反映写入和删除结果，且重复删除不存在的键不会失败。</summary>
        [Test]
        public void HasKeyAndDeleteKey_TrackExistenceAndAllowRepeatedDeletion()
        {
            string key = CreateKey("delete");
            LocalStorage.SetInt(key, 1);

            Assert.That(LocalStorage.HasKey(key), Is.True);

            LocalStorage.DeleteKey(key);

            Assert.That(LocalStorage.HasKey(key), Is.False);
            Assert.DoesNotThrow(() => LocalStorage.DeleteKey(key));
        }

        /// <summary>验证所有公开操作都会拒绝 null 键。</summary>
        [Test]
        public void Operations_NullKeyThrowsArgumentNullException()
        {
            AssertAllOperationsRejectKey<ArgumentNullException>(null);
        }

        /// <summary>验证所有公开操作都会拒绝空字符串或只包含空白的键。</summary>
        /// <param name="key">本用例验证的无效非 null 键。</param>
        [TestCase("")]
        [TestCase(" ")]
        [TestCase("\t")]
        public void Operations_EmptyOrWhitespaceKeyThrowsArgumentException(string key)
        {
            AssertAllOperationsRejectKey<ArgumentException>(key);
        }

        /// <summary>验证字符串写入拒绝 null 值，同时不创建对应键。</summary>
        [Test]
        public void SetString_NullValueThrowsArgumentNullException()
        {
            string key = CreateKey("null-string");

            Assert.Throws<ArgumentNullException>(() => LocalStorage.SetString(key, null));
            Assert.That(PlayerPrefs.HasKey(key), Is.False);
        }

        /// <summary>创建并登记一个仅属于当前测试用例的 PlayerPrefs 键。</summary>
        /// <param name="suffix">说明键用途的非空后缀。</param>
        /// <returns>带全局唯一片段的测试键。</returns>
        private string CreateKey(string suffix)
        {
            string key = $"tests.core.common.local-storage.{Guid.NewGuid():N}.{suffix}";
            createdKeys.Add(key);
            return key;
        }

        /// <summary>断言全部公开操作都以指定异常类型拒绝同一个无效键。</summary>
        /// <typeparam name="TException">每个操作预期抛出的参数异常类型。</typeparam>
        /// <param name="key">要传给全部公开操作的无效键。</param>
        private static void AssertAllOperationsRejectKey<TException>(string key)
            where TException : Exception
        {
            Assert.Throws<TException>(() => LocalStorage.SetInt(key, 1));
            Assert.Throws<TException>(() => LocalStorage.GetInt(key));
            Assert.Throws<TException>(() => LocalStorage.SetFloat(key, 1f));
            Assert.Throws<TException>(() => LocalStorage.GetFloat(key));
            Assert.Throws<TException>(() => LocalStorage.SetString(key, "value"));
            Assert.Throws<TException>(() => LocalStorage.GetString(key));
            Assert.Throws<TException>(() => LocalStorage.SetBool(key, true));
            Assert.Throws<TException>(() => LocalStorage.GetBool(key));
            Assert.Throws<TException>(() => LocalStorage.HasKey(key));
            Assert.Throws<TException>(() => LocalStorage.DeleteKey(key));
        }
    }
}
