using System.Reflection;
using HarmonyLib;

namespace ToasterReskinLoader.core;

/// b1494 removed MonoBehaviourSingleton<T>.Instance / NetworkBehaviourSingleton<T>.Instance.
/// The private static `instance` backing field on the closed generic base remains; read it.
/// Null until the scene object has woken, reset when it is destroyed.
public static class GameSingleton<T> where T : UnityEngine.Object
{
    private static readonly FieldInfo Field = AccessTools.Field(typeof(T).BaseType, "instance");

    public static T Instance => Field != null ? (T)Field.GetValue(null) : null;
}
