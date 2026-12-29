using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Matgate.Files;
using Matgate.Models;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// The files of an agent for the file manager: Matgate's <c>/app/api/files/&lt;id&gt;/…</c>, the file manager of its page for the device token of this computer. The folders are the
/// ones the agent shares; the top lists them.
/// </summary>
internal sealed class AgentFileStore : IFileStore
{
    private readonly HttpClient _http;
    private readonly string _address;
    private readonly string _server;

    private AgentFileStore(MatgateAccount account, string token, Guid agent)
    {
        _http = MatgateService.CreateHttp(token);
        _http.Timeout = Timeout.InfiniteTimeSpan; // a large file takes as long as it takes; every call can be cancelled
        _address = $"{account.ServerUrl}/app/api/files/{agent:D}/";
        _server = account.Name;
    }

    public static AgentFileStore Of(RemoteConnection connection)
    {
        var (account, token, agent) = MatgateService.SignedInFor(connection);
        return new AgentFileStore(account, token, agent);
    }

    /// <summary>The same for two sessions of the same agent.</summary>
    public string Place => _address;

    public async Task<FileGatewayListResult> ListAsync(string? path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "list?path=" + Uri.EscapeDataString(path ?? "/"), null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<FileGatewayListResult>(cancellationToken) ?? throw new RemoteFileException(RemoteFileFailure.Other, T("Der MatGate-Server hat keine Dateiliste geliefert.", "The MatGate server delivered no list of files."));
    }

    public async Task<FileGatewayDownload> DownloadAsync(string path, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, "download?path=" + Uri.EscapeDataString(path), null, cancellationToken);
        return new FileGatewayDownload(await response.Content.ReadAsStreamAsync(cancellationToken), RemoteFiles.FileNameFromPath(path), response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
    }

    public async Task UploadAsync(string folder, Stream content, string fileName, CancellationToken cancellationToken)
    {
        using var file = new StreamContent(content, 256 * 1024);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(folder), "path" },
            { new StringContent("1"), "overwrite" }, // as every other file connection does; the file manager asks before
            { file, "file", fileName },
        };
        using var _ = await SendAsync(HttpMethod.Post, "upload", form, cancellationToken);
    }

    /// <summary>A new, empty file; one of that name stays as it is.</summary>
    public async Task CreateFileAsync(string folder, string name, CancellationToken cancellationToken)
    {
        if ((await ListAsync(folder, cancellationToken)).Entries.Any(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw Exists();
        }

        await UploadAsync(folder, new MemoryStream(), name, cancellationToken);
    }

    public Task CreateDirectoryAsync(string folder, string name, CancellationToken cancellationToken) => PostAsync("mkdir", new { path = folder, name }, cancellationToken);

    public Task DeleteAsync(string path, CancellationToken cancellationToken) => PostAsync("delete", new { paths = new[] { path } }, cancellationToken);

    public async Task<bool> RenameAsync(string path, string newPath, CancellationToken cancellationToken)
    {
        var (folder, name) = (RemoteFiles.ParentVirtualPath(newPath), RemoteFiles.FileNameFromPath(newPath));
        if (RemoteFiles.ParentVirtualPath(path) == folder)
        {
            await PostAsync("rename", new { path, name }, cancellationToken);
            return true;
        }

        if (RemoteFiles.FileNameFromPath(path) != name)
        {
            return false; // elsewhere and under another name: copied and deleted
        }

        await PostAsync("move", new { paths = new[] { path }, destinationPath = folder }, cancellationToken);
        return true;
    }

    private async Task PostAsync(string what, object body, CancellationToken cancellationToken)
    {
        using var _ = await SendAsync(HttpMethod.Post, what, JsonContent.Create(body), cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string what, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, _address + what) { Content = content };
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new RemoteFileException(RemoteFileFailure.Unreachable, F("„{0}“ ist nicht erreichbar.", "“{0}” is not reachable.", _server));
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            throw await ProblemAsync(response, cancellationToken);
        }
    }

    private async Task<Exception> ProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        FileProblem? problem = null;
        try
        {
            problem = await response.Content.ReadFromJsonAsync<FileProblem>(cancellationToken);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or HttpRequestException)
        {
        }

        return (response.StatusCode, problem?.Code) switch
        {
            (HttpStatusCode.Unauthorized, _) => new BusinessException(F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden.", "This computer is no longer signed in at “{0}” – please sign in again.", _server)),
            (_, "notFound") or (HttpStatusCode.NotFound, _) => new RemoteFileException(RemoteFileFailure.NotFound, T("Diese Datei oder diesen Ordner gibt es dort nicht mehr.", "This file or folder is no longer there.")),
            (_, "exists") => Exists(),
            (_, "readOnly") or (HttpStatusCode.Forbidden, _) => new RemoteFileException(RemoteFileFailure.Denied, T("Hier darfst du nichts ändern.", "You may not change anything here.")),
            (_, "unreachable") => new RemoteFileException(RemoteFileFailure.Unreachable, T("Der Agent antwortet nicht.", "The agent does not answer.")),
            _ => new RemoteFileException(RemoteFileFailure.Other, problem?.Error is { Length: > 0 } words ? words : F("Der MatGate-Server hat das nicht angenommen ({0}).", "The MatGate server did not accept that ({0}).", (int)response.StatusCode)),
        };
    }

    private static RemoteFileException Exists() => new(RemoteFileFailure.Exists, T("Diesen Namen gibt es hier schon.", "This name already exists here."));

    private sealed record FileProblem(string? Code, string? Error);
}
