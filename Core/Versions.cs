namespace EnemySyncRevamped.Core;

public static class Versions {
    /// <summary>(epoch, seq) ordering: a newer owner always wins, then the higher sequence number.</summary>
    public static bool IsNewer(uint epoch, uint seq, uint lastEpoch, uint lastSeq) {
        return epoch > lastEpoch || (epoch == lastEpoch && seq > lastSeq);
    }
}
