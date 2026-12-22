using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace LocalPrintSign.Core
{
    public static class JsonCodec
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static DataContractJsonSerializer CreateSerializer<T>()
        {
            var settings = new DataContractJsonSerializerSettings
            {
                UseSimpleDictionaryFormat = true
            };
            return new DataContractJsonSerializer(typeof(T), settings);
        }

        public static string Serialize<T>(T value)
        {
            using (var ms = new MemoryStream())
            {
                var serializer = CreateSerializer<T>();
                serializer.WriteObject(ms, value);
                return Utf8NoBom.GetString(ms.ToArray());
            }
        }

        public static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                byte[] bytes = Utf8NoBom.GetBytes(json);
                using (var ms = new MemoryStream(bytes))
                {
                    var serializer = CreateSerializer<T>();
                    return serializer.ReadObject(ms) as T;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
