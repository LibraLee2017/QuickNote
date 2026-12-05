using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace QuickNote
{
    /// <summary>
    /// 极简 JSON 读写。使用 .NET Framework 内置的 DataContractJsonSerializer，
    /// 不引入任何 NuGet 依赖，保证 Release 产物为单文件 exe。
    /// </summary>
    internal static class JsonHelper
    {
        public static string Serialize<T>(T value)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
            using (MemoryStream ms = new MemoryStream())
            {
                serializer.WriteObject(ms, value);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            using (MemoryStream ms = new MemoryStream(bytes))
            {
                return serializer.ReadObject(ms) as T;
            }
        }

        /// <summary>先写临时文件再整体替换，避免写到一半崩溃损坏主文件。</summary>
        public static void AtomicWrite(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string temp = path + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            File.Copy(temp, path, true);
            File.Delete(temp);
        }
    }
}
