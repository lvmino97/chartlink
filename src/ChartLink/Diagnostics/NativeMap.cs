using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace ChartLink.Diagnostics
{
    /// <summary>
    /// Resolves the game's original (obfuscated) member names to the generated
    /// Il2CppInterop names. Il2CppInterop renumbers obfuscated members on every
    /// game build, so patching or reflecting by the generated names breaks when
    /// the game updates. The original names in the binary are stable.
    /// </summary>
    public static class NativeMap
    {
        private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public static string Unescape(string name)
        {
            if (name == null) return "(null)";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (c < 128) sb.Append(c);
                else sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            return sb.ToString();
        }

        public static string Escape(string name)
        {
            if (name == null) return null;
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (c >= 32 && c < 127 && c != '\\') sb.Append(c);
                else if (c == '\\') sb.Append("\\\\");
                else sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            return sb.ToString();
        }

        public static List<string> GetRealMethodNames(Type type)
        {
            var result = new List<string>();
            if (type == null || type.ContainsGenericParameters) return result;
            foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType != typeof(IntPtr) || !f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal)) continue;
                try
                {
                    var p = (IntPtr)f.GetValue(null);
                    if (p == IntPtr.Zero) continue;
                    var n = IL2CPP.il2cpp_method_get_name(p);
                    if (n != IntPtr.Zero) result.Add(Marshal.PtrToStringUTF8(n));
                }
                catch { }
            }
            return result;
        }

        public static List<string> GetRealFieldNames(Type type)
        {
            var result = new List<string>();
            if (type == null || type.ContainsGenericParameters) return result;
            foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType != typeof(IntPtr) || !f.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal)) continue;
                try
                {
                    var p = (IntPtr)f.GetValue(null);
                    if (p == IntPtr.Zero) continue;
                    var n = IL2CPP.il2cpp_field_get_name(p);
                    if (n != IntPtr.Zero) result.Add(Marshal.PtrToStringUTF8(n));
                }
                catch { }
            }
            return result;
        }

        /// <summary>Maps real field name -> generated interop property (field_X) or field.</summary>
        public static Dictionary<string, MemberInfo> MapFields(Type type)
        {
            var map = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
            if (type == null || type.ContainsGenericParameters) return map;
            var realByGenerated = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType != typeof(IntPtr) || !f.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal)) continue;
                try
                {
                    var p = (IntPtr)f.GetValue(null);
                    if (p == IntPtr.Zero) continue;
                    var n = IL2CPP.il2cpp_field_get_name(p);
                    if (n != IntPtr.Zero) realByGenerated[f.Name.Substring("NativeFieldInfoPtr_".Length)] = Marshal.PtrToStringUTF8(n);
                }
                catch { }
            }
            foreach (var kv in realByGenerated)
            {
                var prop = type.GetProperty("field_" + kv.Key, AllDeclared)
                           ?? type.GetProperty("field_" + kv.Key, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop != null) { map[kv.Value] = prop; continue; }
                var field = type.GetField(kv.Key, AllDeclared);
                if (field != null) map[kv.Value] = field;
            }
            return map;
        }

        /// <summary>Maps real method name -> generated MethodInfo. If signature types are given, only matching overloads are returned.</summary>
        public static List<MethodInfo> MapMethods(Type type, string realName, params Type[] parameters)
        {
            var result = new List<MethodInfo>();
            if (type == null || type.ContainsGenericParameters) return result;
            if (parameters != null && parameters.Length == 0) parameters = null; // params omitted => no signature filter
            var generatedNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType != typeof(IntPtr) || !f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal)) continue;
                try
                {
                    var p = (IntPtr)f.GetValue(null);
                    if (p == IntPtr.Zero) continue;
                    var n = IL2CPP.il2cpp_method_get_name(p);
                    if (n != IntPtr.Zero && Marshal.PtrToStringUTF8(n) == realName)
                        generatedNames.Add(f.Name.Substring("NativeMethodInfoPtr_".Length));
                }
                catch { }
            }
            foreach (var m in type.GetMethods(AllDeclared))
            {
                if (!generatedNames.Contains(m.Name) && m.Name != realName) continue;
                if (parameters != null)
                {
                    var ps = m.GetParameters();
                    if (ps.Length != parameters.Length) continue;
                    bool ok = true;
                    for (int i = 0; i < ps.Length; i++) if (ps[i].ParameterType != parameters[i]) { ok = false; break; }
                    if (!ok) continue;
                }
                result.Add(m);
            }
            return result;
        }

        /// <summary>Returns the native Il2Cpp MethodInfo* for the interop method whose original name and signature match.</summary>
        public static IntPtr FindNativeMethodPointer(Type type, string realName, int paramCount, Type param0Type = null)
        {
            if (type == null || type.ContainsGenericParameters) return IntPtr.Zero;
            foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType != typeof(IntPtr) || !f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal)) continue;
                try
                {
                    var p = (IntPtr)f.GetValue(null);
                    if (p == IntPtr.Zero) continue;
                    var n = IL2CPP.il2cpp_method_get_name(p);
                    if (n == IntPtr.Zero || Marshal.PtrToStringUTF8(n) != realName) continue;
                    string suffix = f.Name.Substring("NativeMethodInfoPtr_".Length);
                    foreach (var m in type.GetMethods(AllDeclared))
                    {
                        if (m.Name != suffix && m.Name != realName) continue;
                        var ps = m.GetParameters();
                        if (ps.Length != paramCount) continue;
                        if (paramCount > 0 && param0Type != null && ps[0].ParameterType != param0Type) continue;
                        return p;
                    }
                }
                catch { }
            }
            return IntPtr.Zero;
        }

        /// <summary>Debug summary: which NativeMethodInfoPtr fields match a real name, and the interop methods with those suffixes.</summary>
        public static string DebugMapping(Type type, string realName)
        {
            var sb = new StringBuilder();
            var suffixes = new List<string>();
            foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType != typeof(IntPtr) || !f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal)) continue;
                try
                {
                    var p = (IntPtr)f.GetValue(null);
                    if (p == IntPtr.Zero) continue;
                    var n = IL2CPP.il2cpp_method_get_name(p);
                    if (n != IntPtr.Zero && Marshal.PtrToStringUTF8(n) == realName) suffixes.Add(f.Name.Substring("NativeMethodInfoPtr_".Length));
                }
                catch (Exception ex) { sb.Append("ptrerr:" + ex.GetType().Name + " "); }
            }
            sb.Append("ptrs=[" + string.Join(",", suffixes) + "] methods=[");
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (suffixes.Contains(m.Name) || m.Name == realName)
                    sb.Append(m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + "):" + m.ReturnType.Name + " ");
            }
            sb.Append("]");
            return sb.ToString();
        }

        public static string DescribeType(Type t)
        {
            if (t == null) return "(null)";
            if (t.IsGenericType)
            {
                var name = t.Name;
                int tick = name.IndexOf('`');
                if (tick >= 0) name = name.Substring(0, tick);
                return name + "<" + string.Join(",", t.GetGenericArguments().Select(DescribeType)) + ">";
            }
            return t.Name;
        }

        public static string DumpAssembly(Assembly asm)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# ChartLink native map for " + asm.GetName().Name + " (" + asm.GetName().Version + ")");
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                bool interesting = !string.IsNullOrEmpty(t.Namespace) ? !t.Namespace.StartsWith("Il2Cpp") : true;
                if (!interesting) continue;
                var realMethods = GetRealMethodNames(t);
                var realFields = GetRealFieldNames(t);
                if (realMethods.Count == 0 && realFields.Count == 0) continue;
                sb.AppendLine();
                sb.AppendLine("## " + (string.IsNullOrEmpty(t.Namespace) ? "" : t.Namespace + ".") + t.FullName + " : " + DescribeType(t.BaseType));
                if (realFields.Count > 0)
                {
                    sb.AppendLine("  fields(real): " + string.Join(" | ", realFields.Select(Unescape)));
                }
                var props = t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
                foreach (var p in props)
                {
                    sb.AppendLine("  prop " + p.Name + " : " + DescribeType(p.PropertyType) + (p.CanWrite ? " {get;set;}" : " {get;}"));
                }
                var flds = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(f => f.FieldType != typeof(IntPtr));
                foreach (var f in flds)
                {
                    sb.AppendLine("  field " + f.Name + " : " + DescribeType(f.FieldType));
                }
                if (realMethods.Count > 0)
                {
                    sb.AppendLine("  methods(real): " + string.Join(" | ", realMethods.Distinct().Select(Unescape)));
                }
                var ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => !m.IsSpecialName);
                foreach (var m in ms)
                {
                    sb.AppendLine("  method " + m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => DescribeType(p.ParameterType) + " " + p.Name)) + ") : " + DescribeType(m.ReturnType));
                }
            }
            return sb.ToString();
        }
    }
}
