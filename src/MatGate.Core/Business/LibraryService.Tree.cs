using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

public static partial class LibraryService
{
    /// <summary>
    /// The rows of the tree of the menu. The own library (folders with their sub-folders and connections, then the connections without a folder), each level
    /// sorted by name; then the servers (<see cref="ServerSources"/>, not when a policy turns them off), each under the head of its kind: "MatGate-Server" -
    /// a server with "Verbindungen" (the folders and connections of its library, straight from the copy on this computer, nothing taken over) and its desk
    /// pages - and "MatDesk-Server" with the desk pages (Neue Verbindung, Warteschlange with the number waiting, Meine Computer, Einladungen); with servers
    /// the own library is under "Dieser Computer". At the end "Server hinzufügen" (not when the configuration is locked). Only the rows that show: the children
    /// of a folder or server only when it is in <paramref name="expanded"/>. With a <paramref name="search"/> (name, address, user, notes, tags) only the
    /// connections that match and the folders above them, all open (no desk pages, no heads without a match).
    /// </summary>
    public static IReadOnlyList<LibraryTreeRow> Tree(string search, IReadOnlySet<Guid> expanded)
    {
        var term = search.Trim();
        var own = OwnRows(term, expanded);
        var sources = AccessPolicy.IsMatgateDisabled ? [] : ServerSources.All();
        if (sources.Count == 0)
        {
            return term.Length == 0 && CanAddServer ? [.. own, new LibraryTreeRow { IsAddServer = true }] : own;
        }

        var rows = new List<LibraryTreeRow>();
        if (own.Count > 0 || term.Length == 0)
        {
            rows.Add(new LibraryTreeRow { Section = TreeSection.ThisComputer });
            rows.AddRange(own);
        }

        foreach (var (section, kind) in new[] { (TreeSection.MatgateServers, ServerSourceKind.Matgate), (TreeSection.DeskServers, ServerSourceKind.Desk) })
        {
            var part = new List<LibraryTreeRow>();
            foreach (var source in sources.Where(source => source.Kind == kind))
            {
                AddSource(part, source, term, expanded);
            }

            if (part.Count > 0)
            {
                rows.Add(new LibraryTreeRow { Section = section });
                rows.AddRange(part);
            }
        }

        if (term.Length == 0 && CanAddServer)
        {
            rows.Add(new LibraryTreeRow { IsAddServer = true });
        }

        return rows;
    }

    private static bool CanAddServer => !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;

    /// <summary>The own folders and connections as rows of the tree.</summary>
    private static List<LibraryTreeRow> OwnRows(string term, IReadOnlySet<Guid> expanded)
    {
        var data = LibraryStore.Read();
        var folderIds = data.Folders.Select(folder => folder.Id).ToHashSet();
        var connections = term.Length == 0 ? data.Connections : [.. data.Connections.Where(connection => Matches(connection, term))];
        var byFolder = connections.ToLookup(connection => connection.FolderId is { } id && folderIds.Contains(id) ? id : (Guid?)null);
        var children = data.Folders.ToLookup(folder => folder.ParentId is { } parent && folderIds.Contains(parent) ? parent : (Guid?)null);

        // How many connections a folder holds with everything below it (the number beside its name; a search keeps the folders with one).
        var counts = new Dictionary<Guid, int>();
        int Count(Guid folderId)
        {
            if (counts.TryGetValue(folderId, out var known))
            {
                return known;
            }

            counts[folderId] = 0; // a loop of parents counts once
            var count = byFolder[folderId].Count() + children[folderId].Sum(child => Count(child.Id));
            counts[folderId] = count;
            return count;
        }

        var rows = new List<LibraryTreeRow>();
        var visited = new HashSet<Guid>();
        void Add(Guid? parentId, int depth)
        {
            foreach (var folder in children[parentId].OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var count = Count(folder.Id);
                if ((term.Length > 0 && count == 0) || !visited.Add(folder.Id))
                {
                    continue;
                }

                var hasChildren = children[folder.Id].Any() || byFolder[folder.Id].Any();
                var isExpanded = hasChildren && (term.Length > 0 || expanded.Contains(folder.Id));
                rows.Add(new LibraryTreeRow { Folder = folder, Depth = depth, Count = count, HasChildren = hasChildren, IsExpanded = isExpanded });
                if (isExpanded)
                {
                    Add(folder.Id, depth + 1);
                }
            }

            foreach (var connection in byFolder[parentId].OrderBy(connection => connection.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                rows.Add(new LibraryTreeRow { Connection = connection, Depth = depth });
            }
        }

        Add(null, 0);
        return rows;
    }

    /// <summary>
    /// A server and (open) what is below it: a MatGate server's "Verbindungen" (<see cref="AddLibrary"/>), a desk server's pages. With a search only a server whose
    /// library has a match, open. The number beside the server: the computers in its waiting queue (once read).
    /// </summary>
    private static void AddSource(List<LibraryTreeRow> rows, ServerSource source, string term, IReadOnlySet<Guid> expanded)
    {
        var children = new List<LibraryTreeRow>();
        if (source.HasLibrary)
        {
            AddLibrary(children, source.Matgate!, MatgateService.Library(source.Matgate!.Id), term, expanded);
        }

        if (term.Length > 0 && children.Count == 0)
        {
            return;
        }

        var queue = source.HasDesk ? ServerSources.Queue(source.Id) : null;
        if (term.Length == 0 && source.HasDesk)
        {
            foreach (var view in Enum.GetValues<DeskView>())
            {
                var counts = view == DeskView.Queue && queue is not null;
                children.Add(new LibraryTreeRow { DeskView = view, SourceId = source.Id, Depth = 1, Count = counts ? queue!.Count : 0, HasQueueCount = counts });
            }
        }

        var open = children.Count > 0 && (term.Length > 0 || expanded.Contains(source.Id));
        rows.Add(new LibraryTreeRow { Source = source, Count = queue?.Count ?? 0, HasQueueCount = queue is not null, HasChildren = children.Count > 0, IsExpanded = open });
        if (open)
        {
            rows.AddRange(children);
        }
    }

    /// <summary>"Verbindungen" of a MatGate server and (open) its folders - the paths of its folders and of its connections - and connections.</summary>
    private static void AddLibrary(List<LibraryTreeRow> rows, MatgateAccount account, MatgateLibrary? library, string term, IReadOnlySet<Guid> expanded)
    {
        var items = (library?.Connections ?? []).Where(item => item.ProtocolKind is not null && (term.Length == 0 || Matches(item, term))).ToList();
        if (term.Length > 0 && items.Count == 0)
        {
            return;
        }

        static string Clean(string path) => string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        static string ParentOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

        // Every folder with the folders above it; with a search only the ones on the way to a match.
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = (term.Length == 0 ? (library?.Folders ?? []).Select(folder => folder.Path) : []).Concat(items.Select(item => item.Folder));
        foreach (var source in sources.Select(Clean).Where(path => path.Length > 0))
        {
            for (var path = source; path.Length > 0 && paths.Add(path); path = ParentOf(path))
            {
            }
        }

        var byFolder = items.ToLookup(item => paths.Contains(Clean(item.Folder)) ? Clean(item.Folder) : "", StringComparer.OrdinalIgnoreCase);
        var children = paths.ToLookup(ParentOf, StringComparer.OrdinalIgnoreCase);
        int Count(string path) => byFolder[path].Count() + children[path].Sum(Count);

        var open = term.Length > 0 || expanded.Contains(LibraryTreeRow.LibraryRootId(account.Id));
        rows.Add(new LibraryTreeRow { IsLibraryRoot = true, MatgateAccountId = account.Id, Depth = 1, Count = items.Count, HasChildren = items.Count > 0 || paths.Count > 0, IsExpanded = open && (items.Count > 0 || paths.Count > 0) });
        if (!open)
        {
            return;
        }

        void Add(string parent, int depth)
        {
            foreach (var path in children[parent].OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase))
            {
                var hasChildren = children[path].Any() || byFolder[path].Any();
                var isExpanded = hasChildren && (term.Length > 0 || expanded.Contains(LibraryTreeRow.MatgateFolderId(account.Id, path)));
                rows.Add(new LibraryTreeRow { MatgateAccountId = account.Id, MatgatePath = path, Depth = depth, Count = Count(path), HasChildren = hasChildren, IsExpanded = isExpanded });
                if (isExpanded)
                {
                    Add(path, depth + 1);
                }
            }

            foreach (var item in byFolder[parent].OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                rows.Add(new LibraryTreeRow { MatgateAccountId = account.Id, MatgateItem = item, Depth = depth });
            }
        }

        Add("", 2);
    }

    internal static bool Matches(MatgateConnectionItem item, string search) =>
        item.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || item.Host.Contains(search, StringComparison.OrdinalIgnoreCase)
        || item.UserName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || item.Notes.Contains(search, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>The folders above a connection or folder (to open the tree down to it), the outermost first.</summary>
    public static IReadOnlyList<Guid> FolderChain(Guid? folderId)
    {
        var folders = LibraryStore.Read().Folders.ToDictionary(folder => folder.Id);
        var chain = new List<Guid>();
        var current = folderId;
        while (current is { } id && folders.TryGetValue(id, out var folder) && !chain.Contains(id))
        {
            chain.Insert(0, id);
            current = folder.ParentId;
        }

        return chain;
    }
}
