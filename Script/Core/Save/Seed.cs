using System;
using Godot;

namespace JustCity.Script.Core.Save;

[GlobalClass]
public partial class Seed : Resource
{
    [Export] public ulong Value { get; set; }

    public Seed()
    {
        Value = BitConverter.ToUInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
    }

    public Seed(ulong seed)
    {
        Value = seed;
    }
}