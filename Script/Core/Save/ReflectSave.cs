#nullable enable

using Godot;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace JustCity.Script.Core.Save;

public static class ReflectSave
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;

    private readonly record struct M(string Name, Type Type, Func<object, object?> Get, Action<object, object?> Set);

    public static string ToJson(Resource r)
    {
        return Json.Stringify(ToDict(r), "\t", true, true);
    }

    public static void FillFromJson(Resource r, string json)
    {
        Variant parsed = Json.ParseString(json);
        if (parsed.VariantType != Variant.Type.Dictionary)
        {
            throw new FormatException("Invalid JSON format");
        }
        FromDict(r, parsed.AsGodotDictionary());
    }

    private static Godot.Collections.Dictionary ToDict(Resource r)
    {
        Godot.Collections.Dictionary dict = [];
        foreach (M m in Members(r.GetType()))
        {
            dict[m.Name] = ToVariant(m.Get(r));
        }
        return dict;
    }

    private static void FromDict(Resource r, Godot.Collections.Dictionary d)
    {
        foreach (M m in Members(r.GetType()))
        {
            if (d.TryGetValue(m.Name, out Variant v) && v.VariantType != Variant.Type.Nil)
            {
                object? val = FromVariant(v, m.Type);
                if (val != null || !typeof(Resource).IsAssignableFrom(m.Type)) m.Set(r, val);
            }
        }
    }

    private static List<M> Members(Type t)
    {
        List<M> members = [];

        foreach (FieldInfo f in t.GetFields(Flags))
        {
            if (f.GetCustomAttribute<ExportAttribute>() is null) continue;
            members.Add(new M(f.Name, f.FieldType, f.GetValue, (o, v) => f.SetValue(o, v)));
        }

        foreach (PropertyInfo p in t.GetProperties(Flags))
        {
            if (p.GetCustomAttribute<ExportAttribute>() is null) continue;
            if (!p.CanRead) continue;
            members.Add(new M(p.Name, p.PropertyType, p.GetValue, (o, v) =>
            {
                if (p.CanWrite) p.SetValue(o, v);
            }));
        }

        return members;
    }

    private static Variant ToVariant(object? o)
    {
        if (o == null) return default;
        if (o is bool bl) return bl;
        if (o is byte bt) return bt;
        if (o is int i) return i;
        if (o is long l) return l;
        if (o is ulong ul) return ul.ToString();
        if (o is float f) return f;
        if (o is double d) return d;
        if (o is string s) return s;
        if (o is short sh) return (int)sh;
        if (o is ushort us) return (int)us;
        if (o is sbyte sb) return (int)sb;
        if (o is uint ui) return (long)ui;
        if (o is Vector2I vi) return new Godot.Collections.Dictionary { ["x"] = vi.X, ["y"] = vi.Y };
        if (o is Color c) return new Godot.Collections.Dictionary { ["r"] = c.R, ["g"] = c.G, ["b"] = c.B, ["a"] = c.A };
        if (o is Vector2 v) return new Godot.Collections.Dictionary { ["x"] = v.X, ["y"] = v.Y };
        if (o is Resource r) return ToDict(r);
        if (o is IEnumerable en && o is not string)
        {
            Godot.Collections.Array array = [];
            foreach (object item in en)
            {
                array.Add(ToVariant(item));
            }
            return array;
        }

        string? str = o.ToString();
        return str ?? string.Empty;
    }

    private static object? FromVariant(Variant v, Type t)
    {
        if (v.VariantType == Variant.Type.Nil) return null;
        if (t == typeof(bool)) return v.AsBool();
        if (t == typeof(byte)) return v.AsByte();
        if (t == typeof(int)) return v.AsInt32();
                if (t == typeof(short)) return (short)v.AsInt32();
        if (t == typeof(ushort)) return (ushort)Math.Max(0, v.AsInt32());
        if (t == typeof(sbyte)) return (sbyte)v.AsInt32();
        if (t == typeof(uint)) return (uint)Math.Max(0L, v.AsInt64());
        if (t == typeof(Vector2I))
        {
            if (v.VariantType != Variant.Type.Dictionary) return Vector2I.Zero;
            Godot.Collections.Dictionary vd = v.AsGodotDictionary();
            int ix = vd.TryGetValue("x", out Variant ivx) ? ivx.AsInt32() : 0;
            int iy = vd.TryGetValue("y", out Variant ivy) ? ivy.AsInt32() : 0;
            return new Vector2I(ix, iy);
        }
        if (t == typeof(Color))
        {
            if (v.VariantType != Variant.Type.Dictionary) return new Color(0f, 0f, 0f, 1f);
            Godot.Collections.Dictionary cd = v.AsGodotDictionary();
            float cr = cd.TryGetValue("r", out Variant vr) ? vr.AsSingle() : 0f;
            float cg = cd.TryGetValue("g", out Variant vg) ? vg.AsSingle() : 0f;
            float cb = cd.TryGetValue("b", out Variant vb) ? vb.AsSingle() : 0f;
            float ca = cd.TryGetValue("a", out Variant va) ? va.AsSingle() : 1f;
            return new Color(cr, cg, cb, ca);
        }
        if (t == typeof(long)) return v.AsInt64();
        if (t == typeof(float)) return v.AsSingle();
        if (t == typeof(double)) return v.AsDouble();
        if (t == typeof(string)) return v.AsString();
        if (t == typeof(ulong))
        {
            if (v.VariantType == Variant.Type.String && ulong.TryParse(v.AsString(), out ulong parsed)) return parsed;
            return v.VariantType == Variant.Type.Float ? (ulong)Math.Max(0.0, v.AsDouble()) : (ulong)Math.Max(0L, v.AsInt64());
        }
        if (t == typeof(Vector2))
        {
            if (v.VariantType != Variant.Type.Dictionary) return Vector2.Zero;
            Godot.Collections.Dictionary d = v.AsGodotDictionary();
            float x = d.TryGetValue("x", out Variant vx) ? vx.AsSingle() : 0f;
            float y = d.TryGetValue("y", out Variant vy) ? vy.AsSingle() : 0f;
            return new Vector2(x, y);
        }
        if (typeof(Resource).IsAssignableFrom(t))
        {
            if (v.VariantType != Variant.Type.Dictionary) return null;
            Resource r = (Resource)Activator.CreateInstance(t)!;
            FromDict(r, v.AsGodotDictionary());
            return r;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Godot.Collections.Array<>))
        {
            object list = Activator.CreateInstance(t)!;
            if (v.VariantType != Variant.Type.Array) return list;
            Type e = t.GetGenericArguments()[0];
            MethodInfo add = t.GetMethod("Add", [e])!;
            foreach (Variant item in v.AsGodotArray())
            {
                add.Invoke(list, [FromVariant(item, e)]);
            }
            return list;
        }
        if (t.IsArray)
        {
            Type e = t.GetElementType()!;
            if (v.VariantType != Variant.Type.Array) return Array.CreateInstance(e, 0);
            Godot.Collections.Array s = v.AsGodotArray();
            Array a = Array.CreateInstance(e, s.Count);
            for (int i = 0; i < s.Count; i++)
            {
                a.SetValue(FromVariant(s[i], e), i);
            }
            return a;
        }
        if (t.IsEnum)
        {
            if (v.VariantType == Variant.Type.String &&
                Enum.TryParse(t, v.AsString(), ignoreCase: true, out object? parsed))
            {
                return parsed;
            }
            if (v.VariantType == Variant.Type.Int || v.VariantType == Variant.Type.Float)
            {
                return Enum.ToObject(t, v.AsInt64());
            }
            return Enum.ToObject(t, 0);
        }

        return null;
    }
}
