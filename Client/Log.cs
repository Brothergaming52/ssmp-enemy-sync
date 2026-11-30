using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace EnemySyncRevamped.Client;

/// <summary>Logging through BepInEx, with one-time warnings so per-frame problems cannot flood the log.</summary>
internal static class Log {
    private static ManualLogSource? _source;
    private static readonly HashSet<string> Reported = new();

    public static bool VerboseEnabled;

    public static void Init(ManualLogSource source) {
        _source = source;
    }

    public static void Info(string message) {
        if (_source != null) _source.LogInfo(message);
        else UnityEngine.Debug.Log("[EnemySync] " + message);
    }

    public static void Warn(string message) {
        if (_source != null) _source.LogWarning(message);
        else UnityEngine.Debug.LogWarning("[EnemySync] " + message);
    }

    public static void Error(string message) {
        if (_source != null) _source.LogError(message);
        else UnityEngine.Debug.LogError("[EnemySync] " + message);
    }

    /// <summary>Detailed tracing, only when "VerboseLogging" is on in the config.</summary>
    public static void Verbose(string message) {
        if (VerboseEnabled) Info(message);
    }

    public static void WarnOnce(string key, string message) {
        if (Reported.Add(key)) Warn(message);
    }

    public static void ErrorOnce(string key, Exception exception) {
        if (Reported.Add(key)) Error($"{key}: {exception}");
    }
}
