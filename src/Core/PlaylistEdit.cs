using System.Text.Json.Nodes;

namespace OneMusic.Core;

/// <summary>재생목록 수정 한 가지 — Removed(곡 ID)가 있으면 빼기, 없으면 Before 줄 앞으로 옮기기 (Before 가 없으면 맨 끝)</summary>
internal sealed record PlaylistStep(string SetId, string? Removed = null, string? Before = null);

/// <summary>고치기 전 순서와 고친 순서를 견주어 YT 에 보낼 일을 가장 적게 만든다</summary>
internal static class PlaylistEdit
{
    /// <summary>한 번에 보내는 수</summary>
    internal const int Batch = 100;

    /// <summary>from → to 로 옮기는 순서. 제자리에 두어도 되는 가장 긴 줄(LIS)은 건드리지 않고, 나머지만 뒤에서부터 자리를 잡는다</summary>
    internal static List<PlaylistStep> Moves(IReadOnlyList<string> from, IReadOnlyList<string> to)
    {
        var at = new Dictionary<string, int>();
        for (var i = 0; i < from.Count; i++) at[from[i]] = i;
        var pos = to.Select(id => at[id]).ToArray();
        var tails = new List<int>();
        var prev = new int[pos.Length];
        for (var i = 0; i < pos.Length; i++)
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (pos[tails[mid]] < pos[i]) lo = mid + 1; else hi = mid;
            }
            prev[i] = lo > 0 ? tails[lo - 1] : -1;
            if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
        }
        var stay = new HashSet<int>();
        for (var i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = prev[i]) stay.Add(i);
        var steps = new List<PlaylistStep>();
        for (var i = to.Count - 1; i >= 0; i--)
            if (!stay.Contains(i)) steps.Add(new PlaylistStep(to[i], Before: i + 1 < to.Count ? to[i + 1] : null));
        return steps;
    }

    /// <summary>YT 가 받아들인 일을 우리 쪽 순서에도 똑같이 (나눠 보내다 끊겨도 어디까지 됐는지 안다)</summary>
    internal static void Apply(List<string> order, IEnumerable<PlaylistStep> steps)
    {
        foreach (var s in steps)
        {
            if (!order.Remove(s.SetId) || s.Removed != null) continue;
            var i = s.Before != null ? order.IndexOf(s.Before) : -1;
            order.Insert(i < 0 ? order.Count : i, s.SetId);
        }
    }

    internal static JsonObject Body(string playlistId, IEnumerable<PlaylistStep> steps)
    {
        var actions = new JsonArray();
        foreach (var s in steps)
        {
            var a = new JsonObject { ["action"] = s.Removed != null ? "ACTION_REMOVE_VIDEO" : "ACTION_MOVE_VIDEO_BEFORE", ["setVideoId"] = s.SetId };
            if (s.Removed != null) a["removedVideoId"] = s.Removed;
            else if (s.Before != null) a["movedSetVideoIdSuccessor"] = s.Before;
            actions.Add((JsonNode)a);
        }
        return new JsonObject { ["playlistId"] = playlistId, ["actions"] = actions };
    }
}
