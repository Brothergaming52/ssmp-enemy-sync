using System;
using System.Collections.Generic;

namespace EnemySyncRevamped.Core;

/// <summary>
/// Builds stable identifiers for scene-placed enemies. Every client loads the same scene file,
/// so the hierarchy path (with an index for same-named siblings) is identical everywhere.
/// </summary>
public static class EntityKeys {
    /// <summary>
    /// How many earlier siblings have exactly the same name as the sibling at <paramref name="index"/>.
    /// </summary>
    public static int SameNameIndex(IReadOnlyList<string> siblingNames, int index) {
        if (index < 0 || index >= siblingNames.Count) throw new ArgumentOutOfRangeException(nameof(index));
        string name = siblingNames[index];
        int count = 0;
        for (int i = 0; i < index; i++) {
            if (string.Equals(siblingNames[i], name, StringComparison.Ordinal)) count++;
        }
        return count;
    }

    public static string Segment(string name, int sameNameIndex) {
        return sameNameIndex == 0 ? name : name + "~" + sameNameIndex;
    }

    public static string Key(string sceneName, IEnumerable<string> segmentsFromRoot) {
        return sceneName + ":" + string.Join("/", segmentsFromRoot);
    }
}

/// <summary>
/// Turns keys into 32-bit IDs, resolving (very unlikely) hash collisions deterministically.
/// One allocator is used per scene, and clients register entities in the same order,
/// so collisions resolve identically on every client.
/// </summary>
public sealed class IdAllocator {
    private readonly Dictionary<uint, string> _used = new();

    public uint Allocate(string key) {
        uint id = Fnv1a.Hash(key);
        int attempt = 1;
        while (_used.ContainsKey(id)) {
            id = Fnv1a.Hash(key + "#" + attempt);
            attempt++;
        }
        _used[id] = key;
        return id;
    }

    public void Clear() => _used.Clear();

    public int Count => _used.Count;
}
