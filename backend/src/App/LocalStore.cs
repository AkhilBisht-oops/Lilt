using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DesktopUI;
using Voice.Contracts;
using Voice.Core;

namespace Voice.App;

// Windows ships SQLite. Keep the bounded local profile in one atomic, user-protected record.
public sealed partial class LocalStore : ILocalStore, INoteStore
{
    const string Sql = "winsqlite3.dll";
    const CallingConvention C = CallingConvention.Cdecl;
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string path, out nint db);
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_close_v2(nint db);
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out nint statement, nint tail);
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_step(nint statement);
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_finalize(nint statement);
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_bind_blob(nint statement, int index, byte[] bytes, int length, nint destructor);
    [DllImport(Sql, CallingConvention = C)] static extern nint sqlite3_column_blob(nint statement, int col);
    [DllImport(Sql, CallingConvention = C)] static extern int sqlite3_column_bytes(nint statement, int col);

    nint db;
    const int MaxBytes = 16 * 1024 * 1024;
    public LocalStore(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            Check(sqlite3_open16(Path.Combine(directory, "voice.db"), out db));
            Execute("PRAGMA secure_delete=ON");
            Execute("CREATE TABLE IF NOT EXISTS profile (id INTEGER PRIMARY KEY CHECK(id=1), payload BLOB NOT NULL)");
        }
        catch { Dispose(); throw; }
    }
    static void Check(int status)
    {
        if (status != 0) throw new IOException($"SQLite operation failed ({status}).");
    }
    byte[]? Execute(string query, byte[]? data = null, bool read = false)
    {
        ObjectDisposedException.ThrowIf(db == 0, this);
        Check(sqlite3_prepare_v2(db, query, -1, out var statement, 0));
        try
        {
            if (data != null) Check(sqlite3_bind_blob(statement, 1, data, data.Length, -1));
            int rc = sqlite3_step(statement);
            if (rc == 101) return null;
            if (rc != 100) Check(rc);
            if (!read) return null;
            int n = sqlite3_column_bytes(statement, 0);
            if (n is <= 0 or > MaxBytes) throw new InvalidDataException();
            var value = new byte[n];
            Marshal.Copy(sqlite3_column_blob(statement, 0), value, 0, n);
            return ProtectedData.Unprotect(value, null, DataProtectionScope.CurrentUser);
        }
        finally { sqlite3_finalize(statement); }
    }
    public byte[]? Read() => Execute("SELECT payload FROM profile WHERE id=1", read: true);
    public void Replace(byte[] state)
    {
        byte[] encrypted = ProtectedData.Protect(state, null, DataProtectionScope.CurrentUser);
        if (encrypted.Length > MaxBytes) throw new InvalidDataException();
        Execute("INSERT OR REPLACE INTO profile (id,payload) VALUES (1,?1)", encrypted);
    }
    public void Dispose() { if (db != 0) { sqlite3_close_v2(db); db = 0; } }
}

public sealed record Profile
{
    public int Version { get; init; } = 1;
    public Preferences Settings { get; init; } = new() { Shortcut = "Ctrl+Shift+Space", Model = Models.Tiny.Name, Tray = true };
    public string AssistantStyle { get; init; } = "";
    public string DeviceId { get; init; } = "";
    // Empty values preserve the pre-upgrade behaviour for existing profiles.
    public string LastMultilingual { get; init; } = "";
    public bool PreferHindiBase { get; init; }
    public bool PreferRomanHinglish { get; init; }
    public bool PreferSwift { get; init; }
    public Routine[] Routines { get; init; } = [];
    public ReminderItem[] Reminders { get; init; } = [];
    public Entry[] Entries { get; init; } = [];
    public Transcript[] History { get; init; } = [];
    public bool Ready { get; init; }
    public long Words { get; init; }
    public long Sessions { get; init; }
    public long SpokenTicks { get; init; }
    public static Profile Read(ILocalStore store)
    {
        var data = store.Read();
        if (data == null) return new();
        try
        {
            var value = JsonSerializer.Deserialize<Profile>(data);
            if (value?.Version != 1 || value.Settings == null || value.Entries == null || value.History == null ||
                value.Routines == null || value.Reminders == null)
                throw new InvalidDataException("Unknown profile format.");
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    public Profile Prune(DateTime now)
    {
        var from = Settings.Retention switch
        {
            "1 day" => now.AddDays(-1),
            "7 days" => now.AddDays(-7),
            "30 days" => now.AddDays(-30),
            "Until cleared" => DateTime.MinValue,
            _ => throw new InvalidDataException()
        };
        return this with { History = Settings.History ? History.Where(t => t.Time >= from).Take(500).ToArray() : [] };
    }
    public Profile Append(Result item, DateTime now)
    {
        var rows = Settings.History ? History.Prepend(new Transcript(Guid.NewGuid().ToString("N"), now, item.Application, item.Original, item.Text, item.Language)).ToArray() : [];
        return (this with
        {
            Sessions = Sessions + 1,
            Words = Words + Formatting.WordCount(item.Text),
            SpokenTicks = SpokenTicks + item.Duration.Ticks,
            History = rows
        }).Prune(now);
    }
    public void Write(ILocalStore store)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(this);
        try { store.Replace(data); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    public Profile Put(Entry entry, bool importing = false)
    {
        // Corrections following a deletion are specific to the selected script.
        bool afterDelete = entry?.Type == Shell.AfterDelete;
        if (!afterDelete && entry?.Language == Models.Roman) entry = entry with { Language = "Hinglish" };
        if (entry == null || entry.Type is not ("Word" or "Phrase" or "Replacement" or "Snippet" or Shell.AfterDelete)
            || (entry.Language is not ("English" or "Hindi" or "Hinglish") && !(afterDelete && entry.Language == Models.Roman))
            || string.IsNullOrWhiteSpace(entry.Phrase) || entry.Phrase.Length > 160
            || string.IsNullOrWhiteSpace(entry.Result) || entry.Result.Length > (entry.Type == "Snippet" ? 4000 : 240)
            || entry.Phrase.Any(char.IsControl) || entry.Result.Contains('\0')) throw new InvalidDataException();
        var updated = entry with { Phrase = entry.Phrase.Trim(), Id = importing || string.IsNullOrEmpty(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id };
        var others = Entries.Where(e => e.Id != updated.Id).ToArray();
        if (others.Length >= 500 || others.Any(e => e.Language == updated.Language &&
            (e.Type == Shell.AfterDelete) == afterDelete && e.Phrase.Equals(updated.Phrase, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Duplicate or full dictionary.");
        return this with { Entries = [.. others, updated] };
    }
}
