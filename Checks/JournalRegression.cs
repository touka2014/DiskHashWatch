using DiskHashWatch;

internal static class JournalRegression
{
    public static void Run(Action<bool, string> check)
    {
        var move = new JournalMoves.Move("video", "root", "video.mp4", "album", "clip.mp4", 110);
        var old = new JournalMoves.Entry("video", "root", "video.mp4", 0x1000, 100);
        var arrived = new JournalMoves.Entry("video", "album", "clip.mp4", 0x2000, 101);
        var closed = arrived with { Reason = 0x80002000 };
        check(JournalMoves.Proves(move, [old, arrived, closed]), "USN rename pair survives a repeated close record");
        check(!JournalMoves.Proves(move, [arrived, closed]) && !JournalMoves.Proves(move, [old])
            && !JournalMoves.Proves(move, [old, arrived with { Id = "another file" }]),
            "absent, truncated and unrelated USN pairs cannot confirm a move");
        check(!JournalMoves.Proves(move, [old, arrived, old with { Id = "another file", Reason = 0x100 }])
            && !JournalMoves.Proves(move, [old, arrived, arrived with { Reason = 0x10000 }])
            && !JournalMoves.Proves(move, [old, arrived, arrived with { Reason = 0x200 }]),
            "reused path, hard link or deleted object invalidates journal proof");
        check(!JournalMoves.Proves(move, [old with { Time = 120 }, arrived])
            && !JournalMoves.Proves(move, [old, arrived, old with { Id = "root" }]),
            "moves after the missing observation and ambiguous previous directories require manual confirmation");
    }
}
