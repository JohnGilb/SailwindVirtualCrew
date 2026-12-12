using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Formatters.Binary;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// Reads BinaryFormatter saves written by the game's Mono runtime under .NET Framework.
    ///
    /// Mono serializes a string-keyed Dictionary's comparer as a Mono-only type, which .NET Framework cannot
    /// load (it arrives as TypeLoadExceptionHolder and Dictionary.OnDeserialization throws "Object must
    /// implement IConvertible"). This surrogate rebuilds every Dictionary from its KeyValuePairs with the
    /// default comparer, which is what the mod uses anyway. Test-only: in game, Mono reads its own format.
    /// </summary>
    internal static class MonoSaveReader
    {
        public static T Read<T>(string path)
        {
            using (var fs = File.OpenRead(path))
                return (T)new BinaryFormatter { SurrogateSelector = new DictionarySelector() }.Deserialize(fs);
        }

        private sealed class DictionarySelector : ISurrogateSelector
        {
            private ISurrogateSelector _next;
            public void ChainSelector(ISurrogateSelector selector) => _next = selector;
            public ISurrogateSelector GetNextSelector() => _next;

            public ISerializationSurrogate GetSurrogate(Type type, StreamingContext context, out ISurrogateSelector selector)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
                {
                    selector = this;
                    return new DictionarySurrogate();
                }
                selector = null;
                return null;
            }
        }

        private sealed class DictionarySurrogate : ISerializationSurrogate
        {
            public void GetObjectData(object obj, SerializationInfo info, StreamingContext context) =>
                throw new NotSupportedException("read-only");

            public object SetObjectData(object obj, SerializationInfo info, StreamingContext context, ISurrogateSelector selector)
            {
                Type t = obj.GetType();
                // obj is an uninitialised Dictionary: run its default constructor on it in place.
                t.GetConstructor(Type.EmptyTypes).Invoke(obj, null);
                Type pairType = typeof(KeyValuePair<,>).MakeGenericType(t.GetGenericArguments());
                // Empty dictionaries are written without KeyValuePairs.
                Array pairs = null;
                foreach (SerializationEntry e in info)
                    if (e.Name == "KeyValuePairs") pairs = info.GetValue("KeyValuePairs", pairType.MakeArrayType()) as Array;
                if (pairs != null)
                {
                    PropertyInfo key = pairType.GetProperty("Key"), value = pairType.GetProperty("Value");
                    var dict = (IDictionary)obj;
                    foreach (object pair in pairs) dict[key.GetValue(pair)] = value.GetValue(pair);
                }
                return obj;
            }
        }
    }
}
