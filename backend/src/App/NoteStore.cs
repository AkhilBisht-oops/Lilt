using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DesktopUI;

namespace Voice.App;

public interface INoteStore
{
    void SaveNote(SavedNote note);
    IReadOnlyList<SavedNote> RecentNotes();
}

public sealed partial class LocalStore
{
    // saveNote accepts only the reviewed text and host-issued metadata.
    // Keep the table separate from dictation history, with no raw transcript column.
    void EnsureNotes() => Execute("CREATE TABLE IF NOT EXISTS notes (id BLOB UNIQUE NOT NULL, payload BLOB NOT NULL)");

    public void SaveNote(SavedNote note)
    {
        if (note.Id == Guid.Empty || string.IsNullOrWhiteSpace(note.Text) || note.Text.Length > NoteDraft.Limit)
            throw new ArgumentException("Invalid note.");
        EnsureNotes();
        var id = note.Id.ToByteArray();
        var payload = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(note), null, DataProtectionScope.CurrentUser);
        Check(sqlite3_prepare_v2(db, "INSERT INTO notes (id,payload) VALUES (?1,?2)", -1, out var stmt, 0));
        try
        {
            Check(sqlite3_bind_blob(stmt, 1, id, id.Length, -1));
            Check(sqlite3_bind_blob(stmt, 2, payload, payload.Length, -1));
            int rc = sqlite3_step(stmt);
            if (rc != 101) Check(rc);
        }
        finally { sqlite3_finalize(stmt); }
    }

    public IReadOnlyList<SavedNote> RecentNotes()
    {
        ObjectDisposedException.ThrowIf(db == 0, this);
        Check(sqlite3_prepare_v2(db, "SELECT 1 FROM sqlite_master WHERE type='table' AND name='notes'", -1, out var exists, 0));
        try
        {
            int found = sqlite3_step(exists);
            if (found == 101) return [];
            if (found != 100) Check(found);
        }
        finally { sqlite3_finalize(exists); }
        Check(sqlite3_prepare_v2(db, "SELECT payload FROM notes ORDER BY rowid DESC LIMIT 100", -1, out var stmt, 0));
        try
        {
            List<SavedNote> notes = [];
            int rc;
            while ((rc = sqlite3_step(stmt)) == 100)
            {
                int n = sqlite3_column_bytes(stmt, 0);
                if (n is <= 0 or > 131072) throw new InvalidDataException();
                var bytes = new byte[n];
                Marshal.Copy(sqlite3_column_blob(stmt, 0), bytes, 0, n);
                var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
                notes.Add(JsonSerializer.Deserialize<SavedNote>(plain) ?? throw new InvalidDataException());
            }
            if (rc != 101) Check(rc);
            return notes;
        }
        finally { sqlite3_finalize(stmt); }
    }
}
