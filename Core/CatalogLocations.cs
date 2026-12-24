namespace DiskHashWatch;

public sealed partial class Catalog
{
    internal bool HasPendingLocationCandidates()
    {
        using var query = Cmd(db, """
            SELECT 1 FROM files f JOIN files c ON c.hash=f.hash AND c.path!=f.path
            WHERE f.state='missing' AND c.due IS NOT NULL AND NOT EXISTS(
              SELECT 1 FROM observations WHERE path=f.path)
              AND NOT EXISTS(SELECT 1 FROM relinkRequests WHERE source=f.path) LIMIT 1
            """);
        return query.ExecuteScalar() != null;
    }

    internal int RecoverJournalMoves(string root, string volume, CancellationToken token, RuntimeDiagnostics? diagnostics = null)
    {
        // Limit work on startup. Restrict journal matching to one missing and one
        // currently verified new pathname per digest within this catalog.
        using var read = Connect();
        using var query = Cmd(read, """
            SELECT f.path,f.state,f.detail,f.hash,f.actual,f.seen,f.gen,c.path
            FROM files f JOIN files c ON c.hash=f.hash AND c.state='ok' AND c.actual=c.hash AND c.due IS NULL
            WHERE f.state='missing' AND f.due IS NULL
              AND f.detail IN ('原路径已不存在，可能已移动或删除','上级目录已移动或删除')
              AND NOT EXISTS(SELECT 1 FROM observations o WHERE o.path=f.path)
              AND NOT EXISTS(SELECT 1 FROM files d WHERE d.hash=f.hash AND d.path NOT IN (f.path,c.path))
              AND NOT EXISTS(SELECT 1 FROM relinkRequests r WHERE r.source=f.path OR r.target=c.path)
            ORDER BY f.seen DESC LIMIT 64
            """);
        List<(Finding Source,string Target,JournalMoves.Move Move,string Id)> candidates = [];
        using (var rows = query.ExecuteReader())
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var issue = new Finding(rows.GetString(0),"missing",rows.GetString(2),rows.GetString(3),null,rows.GetInt64(5))
                    { Generation = rows.GetInt64(6) };
                string target = rows.GetString(7);
                try
                {
                    if (JournalMoves.Inspect(root,volume,issue,target,out var id) is { } move)
                        candidates.Add((issue,target,move,id!));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            }
        if (candidates.Count == 0) return 0;
        var entries = JournalMoves.Read(volume,candidates.Select(x => x.Move).ToArray(),token);
        if (entries == null)
        {
            diagnostics?.Write("journal.unavailable", new { candidates = candidates.Count });
            return 0;
        }
        int queued = 0;
        foreach (var item in candidates)
        {
            if (!JournalMoves.Proves(item.Move,entries)) continue;
            try
            {
                QueueRelink(item.Source,item.Target,volume,journalConfirmed:true,requiredFileId:item.Id);
                queued++;
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException
                                          or System.ComponentModel.Win32Exception) { }
        }
        diagnostics?.Write("journal.review", new { candidates = candidates.Count, queued });
        return queued;
    }

    public IReadOnlyList<string> SuggestLocations(Finding finding)
    {
        if (finding.State != "missing" || finding.Expected == null) return [];
        using var read = Connect();
        using var query = Cmd(read, """
            SELECT f.path FROM files f
            LEFT JOIN fileIdentity a ON a.path=$source
            LEFT JOIN fileIdentity b ON b.path=f.path
            WHERE f.hash=$hash AND f.state='ok' AND f.actual=f.hash
              AND f.due IS NULL AND f.path!=$source
            ORDER BY CASE WHEN a.id=b.id AND a.birth=b.birth AND a.links=1 AND b.links=1
              THEN 0 ELSE 1 END, f.path LIMIT 4
            """, ("hash", finding.Expected), ("source", finding.Path));
        using var rows = query.ExecuteReader();
        List<string> paths = [];
        while (rows.Read()) paths.Add(rows.GetString(0));
        return paths;
    }
}
