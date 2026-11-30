using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using StickyTools.App.Helpers;
using StickyTools.App.Models;

namespace StickyTools.App.Data;

/// <summary>
/// A tiny portable SQLite store. The database lives next to the exe whenever that folder is
/// writable; otherwise it falls back to %LOCALAPPDATA%. No registry, no installer.
/// </summary>
public sealed class NoteDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public NoteDatabase(string databasePath)
    {
        DatabasePath = databasePath;
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();

        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        Execute("PRAGMA journal_mode=DELETE;");
        Execute("PRAGMA synchronous=NORMAL;");
        Execute("PRAGMA busy_timeout=3000;");
        EnsureSchema();
    }

    public string DatabasePath { get; }

    private void EnsureSchema()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS Notes (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Title TEXT NOT NULL DEFAULT '',
                PlainText TEXT NOT NULL DEFAULT '',
                Content BLOB NULL,
                HasImage INTEGER NOT NULL DEFAULT 0,
                Thumbnail BLOB NULL,
                X REAL NOT NULL DEFAULT 0,
                Y REAL NOT NULL DEFAULT 0,
                Width REAL NOT NULL DEFAULT 360,
                Height REAL NOT NULL DEFAULT 340,
                Opacity REAL NOT NULL DEFAULT 1.0,
                Topmost INTEGER NOT NULL DEFAULT 0,
                SortOrder INTEGER NOT NULL DEFAULT 0,
                IsOpen INTEGER NOT NULL DEFAULT 0,
                Color TEXT NOT NULL DEFAULT 'Yellow',
                ToolbarHidden INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Settings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Tabs (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL DEFAULT '畫布 1',
                SortOrder INTEGER NOT NULL DEFAULT 0,
                CanvasWidth REAL NOT NULL DEFAULT 2000,
                CanvasHeight REAL NOT NULL DEFAULT 1400,
                CurrentInkStep INTEGER NOT NULL DEFAULT -1,
                Theme TEXT NOT NULL DEFAULT '',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS CanvasImages (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TabId INTEGER NOT NULL DEFAULT 1,
                X REAL NOT NULL DEFAULT 0,
                Y REAL NOT NULL DEFAULT 0,
                Width REAL NOT NULL DEFAULT 320,
                Height REAL NOT NULL DEFAULT 240,
                Data BLOB NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS InkSteps (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TabId INTEGER NOT NULL,
                Step INTEGER NOT NULL,
                Data BLOB NOT NULL,
                CreatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS NoteObjects (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                NoteId INTEGER NOT NULL,
                Kind TEXT NOT NULL DEFAULT 'image',
                X REAL NOT NULL DEFAULT 0,
                Y REAL NOT NULL DEFAULT 0,
                Width REAL NOT NULL DEFAULT 240,
                Height REAL NOT NULL DEFAULT 180,
                Z INTEGER NOT NULL DEFAULT 0,
                Data BLOB NULL,
                Payload TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS Trash (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Kind TEXT NOT NULL,
                Name TEXT NOT NULL DEFAULT '',
                OriginalTabId INTEGER NOT NULL DEFAULT 0,
                DeletedAt TEXT NOT NULL,
                Payload BLOB NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_CanvasImages_Tab ON CanvasImages(TabId);
            CREATE INDEX IF NOT EXISTS IX_InkSteps_Tab ON InkSteps(TabId, Step);
            CREATE INDEX IF NOT EXISTS IX_NoteObjects_Note ON NoteObjects(NoteId);
            CREATE INDEX IF NOT EXISTS IX_Trash_DeletedAt ON Trash(DeletedAt);
            """);

        // Forward-compatible additions for databases created by earlier builds.
        EnsureColumn("Notes", "Thumbnail", "BLOB NULL");
        EnsureColumn("Notes", "Color", "TEXT NOT NULL DEFAULT 'Yellow'");
        EnsureColumn("Notes", "ToolbarHidden", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("Notes", "IsOpen", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("Notes", "TabId", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumn("Notes", "CanvasX", "REAL NOT NULL DEFAULT -1");
        EnsureColumn("Notes", "CanvasY", "REAL NOT NULL DEFAULT -1");
        EnsureColumn("Notes", "CanvasWidth", "REAL NOT NULL DEFAULT 236");
        EnsureColumn("Notes", "CanvasHeight", "REAL NOT NULL DEFAULT 208");
        EnsureColumn("Notes", "CanvasZ", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("CanvasImages", "ZIndex", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("Tabs", "Theme", "TEXT NOT NULL DEFAULT ''");

        // The palette lost its cream paper. Existing notes move to the default paper
        // colour; NotePalette.Get() would fall back anyway, but the stored value
        // should match what the picker shows.
        Execute("UPDATE Notes SET Color = 'Yellow' WHERE Color = 'Cream';");
        MigrateNoteColors();

        EnsureDefaultTab();
    }

    /// <summary>Maps the old 27-colour note keys onto the current 10 solid + 12 gradient set.</summary>
    private void MigrateNoteColors()
    {
        var colors = new List<string>();
        using (var read = _connection.CreateCommand())
        {
            read.CommandText = "SELECT DISTINCT Color FROM Notes;";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0)) colors.Add(reader.GetString(0));
            }
        }

        foreach (var oldKey in colors)
        {
            var newKey = NotePalette.MigrateLegacyKey(oldKey);
            if (string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase)) continue;
            using var update = _connection.CreateCommand();
            update.CommandText = "UPDATE Notes SET Color = @new WHERE Color = @old;";
            update.Parameters.AddWithValue("@new", newKey);
            update.Parameters.AddWithValue("@old", oldKey);
            update.ExecuteNonQuery();
        }
    }

    private void EnsureDefaultTab()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Tabs;";
            var count = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (count == 0)
            {
                var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                command.CommandText = """
                    INSERT INTO Tabs (Name, SortOrder, CanvasWidth, CanvasHeight, CurrentInkStep, CreatedAt, UpdatedAt)
                    VALUES ('畫布 1', 0, 2000, 1400, -1, @now, @now);
                    """;
                command.Parameters.AddWithValue("@now", now);
                command.ExecuteNonQuery();
            }

            command.Parameters.Clear();
            command.CommandText = "SELECT Id FROM Tabs ORDER BY SortOrder ASC, Id ASC LIMIT 1;";
            var defaultTab = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);

            command.CommandText = """
                UPDATE Notes SET TabId = @tabId
                WHERE TabId NOT IN (SELECT Id FROM Tabs);
                UPDATE Notes SET
                    CanvasX = 24 + ((SortOrder - (SELECT MIN(SortOrder) FROM Notes)) % 4) * 260,
                    CanvasY = 24 + ((SortOrder - (SELECT MIN(SortOrder) FROM Notes)) / 4) * 240
                WHERE CanvasX < 0 OR CanvasY < 0;
                """;
            command.Parameters.AddWithValue("@tabId", defaultTab);
            command.ExecuteNonQuery();
        }
    }

    private void EnsureColumn(string table, string column, string definition)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({table});";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            reader.Close();
            Execute($"ALTER TABLE {table} ADD COLUMN {column} {definition};");
        }
    }

    public List<Note> LoadNotes()
    {
        lock (_gate)
        {
            var result = new List<Note>();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Title, PlainText, Content, HasImage, Thumbnail, X, Y, Width, Height,
                       Opacity, Topmost, SortOrder, IsOpen, Color, CreatedAt, UpdatedAt,
                       TabId, CanvasX, CanvasY, CanvasWidth, CanvasHeight, CanvasZ,
                       ToolbarHidden
                FROM Notes
                ORDER BY SortOrder ASC, Id ASC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var note = new Note
                {
                    Id = reader.GetInt64(0),
                    Title = reader.GetString(1),
                    PlainText = reader.GetString(2),
                    Content = reader.IsDBNull(3) ? Array.Empty<byte>() : (byte[])reader[3],
                    HasImage = reader.GetInt64(4) != 0,
                    X = reader.GetDouble(6),
                    Y = reader.GetDouble(7),
                    Width = reader.GetDouble(8),
                    Height = reader.GetDouble(9),
                    Opacity = reader.GetDouble(10),
                    Topmost = reader.GetInt64(11) != 0,
                    SortOrder = reader.GetInt32(12),
                    IsOpen = reader.GetInt64(13) != 0,
                    Color = reader.GetString(14),
                    CreatedAt = ParseDate(reader.GetString(15)),
                    UpdatedAt = ParseDate(reader.GetString(16)),
                    TabId = reader.GetInt64(17),
                    CanvasX = reader.GetDouble(18),
                    CanvasY = reader.GetDouble(19),
                    CanvasWidth = reader.GetDouble(20),
                    CanvasHeight = reader.GetDouble(21),
                    CanvasZ = reader.GetInt32(22),
                    ToolbarHidden = reader.GetInt32(23) != 0
                };
                if (!reader.IsDBNull(5)) note.ThumbnailBytes = (byte[])reader[5];
                result.Add(note);
            }
            return result;
        }
    }

    public void InsertNote(Note note)
    {
        lock (_gate)
        {
            if (note.CreatedAt == default) note.CreatedAt = DateTime.UtcNow;
            note.UpdatedAt = DateTime.UtcNow;

            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Notes
                    (Title, PlainText, Content, HasImage, Thumbnail, X, Y, Width, Height,
                     Opacity, Topmost, SortOrder, IsOpen, Color, CreatedAt, UpdatedAt,
                     TabId, CanvasX, CanvasY, CanvasWidth, CanvasHeight, CanvasZ, ToolbarHidden)
                VALUES
                    (@title, @plain, @content, @hasImage, @thumbnail, @x, @y, @width, @height,
                     @opacity, @topmost, @sortOrder, @isOpen, @color, @createdAt, @updatedAt,
                     @tabId, @canvasX, @canvasY, @canvasWidth, @canvasHeight, @canvasZ, @toolbarHidden);
                SELECT last_insert_rowid();
                """;
            AddCommonParameters(command, note);
            note.Id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// 寫回便利貼的內文／標題／顏色。
    /// <paramref name="touchUpdatedAt"/> = false 時不蓋「最後修改時間」，
    /// 給「只換顏色」這種不算編輯內文的動作使用。
    /// </summary>
    public void UpdateContent(Note note, bool touchUpdatedAt = true)
    {
        lock (_gate)
        {
            if (touchUpdatedAt) note.UpdatedAt = DateTime.UtcNow;
            using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE Notes SET
                    Title = @title,
                    PlainText = @plain,
                    Content = @content,
                    HasImage = @hasImage,
                    Thumbnail = @thumbnail,
                    Color = @color,
                    UpdatedAt = @updatedAt
                WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@id", note.Id);
            command.Parameters.AddWithValue("@title", note.Title);
            command.Parameters.AddWithValue("@plain", note.PlainText);
            command.Parameters.AddWithValue("@content", note.Content ?? Array.Empty<byte>());
            command.Parameters.AddWithValue("@hasImage", note.HasImage ? 1 : 0);
            AddNullableBlob(command, "@thumbnail", note.ThumbnailBytes);
            command.Parameters.AddWithValue("@color", note.Color ?? "Yellow");
            command.Parameters.AddWithValue("@updatedAt", note.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateState(Note note)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE Notes SET
                    X = @x, Y = @y, Width = @width, Height = @height,
                    Opacity = @opacity, Topmost = @topmost, IsOpen = @isOpen,
                    TabId = @tabId, CanvasX = @canvasX, CanvasY = @canvasY,
                    CanvasWidth = @canvasWidth, CanvasHeight = @canvasHeight, CanvasZ = @canvasZ,
                    ToolbarHidden = @toolbarHidden
                WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@id", note.Id);
            command.Parameters.AddWithValue("@x", note.X);
            command.Parameters.AddWithValue("@y", note.Y);
            command.Parameters.AddWithValue("@width", note.Width);
            command.Parameters.AddWithValue("@height", note.Height);
            command.Parameters.AddWithValue("@opacity", note.Opacity);
            command.Parameters.AddWithValue("@topmost", note.Topmost ? 1 : 0);
            command.Parameters.AddWithValue("@isOpen", note.IsOpen ? 1 : 0);
            command.Parameters.AddWithValue("@tabId", note.TabId);
            command.Parameters.AddWithValue("@canvasX", note.CanvasX);
            command.Parameters.AddWithValue("@canvasY", note.CanvasY);
            command.Parameters.AddWithValue("@canvasWidth", note.CanvasWidth);
            command.Parameters.AddWithValue("@canvasHeight", note.CanvasHeight);
            command.Parameters.AddWithValue("@canvasZ", note.CanvasZ);
            command.Parameters.AddWithValue("@toolbarHidden", note.ToolbarHidden ? 1 : 0);
            command.ExecuteNonQuery();
        }
    }

    public void UpdateSortOrders(IReadOnlyList<Note> notes)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE Notes SET SortOrder = @sortOrder WHERE Id = @id;";
            var sortParameter = command.Parameters.Add("@sortOrder", SqliteType.Integer);
            var idParameter = command.Parameters.Add("@id", SqliteType.Integer);
            for (var i = 0; i < notes.Count; i++)
            {
                notes[i].SortOrder = i;
                sortParameter.Value = i;
                idParameter.Value = notes[i].Id;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    public int GetNextSortOrder()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(MIN(SortOrder), 0) - 1 FROM Notes;";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void DeleteNote(long id)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                DELETE FROM NoteObjects WHERE NoteId = @id;
                DELETE FROM Notes WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }
    }

    public List<CanvasTab> LoadTabs()
    {
        lock (_gate)
        {
            var result = new List<CanvasTab>();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Name, SortOrder, CanvasWidth, CanvasHeight, CurrentInkStep, Theme, CreatedAt, UpdatedAt
                FROM Tabs ORDER BY SortOrder ASC, Id ASC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new CanvasTab
                {
                    Id = reader.GetInt64(0),
                    Name = reader.GetString(1),
                    SortOrder = reader.GetInt32(2),
                    CanvasWidth = reader.GetDouble(3),
                    CanvasHeight = reader.GetDouble(4),
                    CurrentInkStep = reader.GetInt32(5),
                    Theme = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    CreatedAt = ParseDate(reader.GetString(7)),
                    UpdatedAt = ParseDate(reader.GetString(8))
                });
            }
            return result;
        }
    }

    public int GetNextTabSortOrder()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(MAX(SortOrder), -1) + 1 FROM Tabs;";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void InsertTab(CanvasTab tab)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            tab.CreatedAt = tab.CreatedAt == default ? now : tab.CreatedAt;
            tab.UpdatedAt = now;
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Tabs (Name, SortOrder, CanvasWidth, CanvasHeight, CurrentInkStep, Theme, CreatedAt, UpdatedAt)
                VALUES (@name, @sortOrder, @width, @height, @ink, @theme, @createdAt, @updatedAt);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("@name", tab.Name);
            command.Parameters.AddWithValue("@sortOrder", tab.SortOrder);
            command.Parameters.AddWithValue("@width", tab.CanvasWidth);
            command.Parameters.AddWithValue("@height", tab.CanvasHeight);
            command.Parameters.AddWithValue("@ink", tab.CurrentInkStep);
            command.Parameters.AddWithValue("@theme", tab.Theme ?? string.Empty);
            command.Parameters.AddWithValue("@createdAt", tab.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("@updatedAt", tab.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
            tab.Id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void UpdateTab(CanvasTab tab)
    {
        lock (_gate)
        {
            tab.UpdatedAt = DateTime.UtcNow;
            using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE Tabs SET Name = @name, SortOrder = @sortOrder, CanvasWidth = @width,
                    CanvasHeight = @height, CurrentInkStep = @ink, Theme = @theme,
                    UpdatedAt = @updatedAt
                WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@id", tab.Id);
            command.Parameters.AddWithValue("@name", tab.Name);
            command.Parameters.AddWithValue("@sortOrder", tab.SortOrder);
            command.Parameters.AddWithValue("@width", tab.CanvasWidth);
            command.Parameters.AddWithValue("@height", tab.CanvasHeight);
            command.Parameters.AddWithValue("@ink", tab.CurrentInkStep);
            command.Parameters.AddWithValue("@theme", tab.Theme ?? string.Empty);
            command.Parameters.AddWithValue("@updatedAt", tab.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateTabOrder(IReadOnlyList<CanvasTab> tabs)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE Tabs SET SortOrder = @sortOrder WHERE Id = @id;";
            var sort = command.Parameters.Add("@sortOrder", SqliteType.Integer);
            var id = command.Parameters.Add("@id", SqliteType.Integer);
            for (var i = 0; i < tabs.Count; i++)
            {
                tabs[i].SortOrder = i;
                sort.Value = i;
                id.Value = tabs[i].Id;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    public void DeleteTab(long id)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM InkSteps WHERE TabId = @id;
                DELETE FROM CanvasImages WHERE TabId = @id;
                DELETE FROM Notes WHERE TabId = @id;
                DELETE FROM Tabs WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public List<CanvasImage> LoadCanvasImages(long tabId)
    {
        lock (_gate)
        {
            var result = new List<CanvasImage>();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT Id, TabId, X, Y, Width, Height, ZIndex, Data, CreatedAt, UpdatedAt
                FROM CanvasImages WHERE TabId = @tabId ORDER BY Id ASC;
                """;
            command.Parameters.AddWithValue("@tabId", tabId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var image = new CanvasImage
                {
                    Id = reader.GetInt64(0),
                    TabId = reader.GetInt64(1),
                    X = reader.GetDouble(2),
                    Y = reader.GetDouble(3),
                    Width = reader.GetDouble(4),
                    Height = reader.GetDouble(5),
                    ZIndex = reader.GetInt32(6),
                    CreatedAt = ParseDate(reader.GetString(8)),
                    UpdatedAt = ParseDate(reader.GetString(9))
                };
                image.SetData((byte[])reader[7]);
                result.Add(image);
            }
            return result;
        }
    }

    public void InsertCanvasImage(CanvasImage image)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            image.CreatedAt = image.CreatedAt == default ? now : image.CreatedAt;
            image.UpdatedAt = now;
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO CanvasImages (TabId, X, Y, Width, Height, ZIndex, Data, CreatedAt, UpdatedAt)
                VALUES (@tabId, @x, @y, @width, @height, @zIndex, @data, @createdAt, @updatedAt);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("@tabId", image.TabId);
            command.Parameters.AddWithValue("@x", image.X);
            command.Parameters.AddWithValue("@y", image.Y);
            command.Parameters.AddWithValue("@width", image.Width);
            command.Parameters.AddWithValue("@height", image.Height);
            command.Parameters.AddWithValue("@zIndex", image.ZIndex);
            command.Parameters.AddWithValue("@data", image.Data);
            command.Parameters.AddWithValue("@createdAt", image.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("@updatedAt", image.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
            image.Id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void UpdateCanvasImage(CanvasImage image)
    {
        lock (_gate)
        {
            image.UpdatedAt = DateTime.UtcNow;
            using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE CanvasImages SET X = @x, Y = @y, Width = @width, Height = @height, ZIndex = @zIndex, UpdatedAt = @updatedAt
                WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@id", image.Id);
            command.Parameters.AddWithValue("@x", image.X);
            command.Parameters.AddWithValue("@y", image.Y);
            command.Parameters.AddWithValue("@width", image.Width);
            command.Parameters.AddWithValue("@height", image.Height);
            command.Parameters.AddWithValue("@zIndex", image.ZIndex);
            command.Parameters.AddWithValue("@updatedAt", image.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
    }

    public void DeleteCanvasImage(long id)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM CanvasImages WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }
    }

    public List<byte[]> LoadInkSteps(long tabId)
    {
        lock (_gate)
        {
            var result = new List<byte[]>();
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT Data FROM InkSteps WHERE TabId = @tabId ORDER BY Step ASC;";
            command.Parameters.AddWithValue("@tabId", tabId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) result.Add((byte[])reader[0]);
            return result;
        }
    }

    public int AddInkStep(long tabId, int currentStep, byte[] data)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM InkSteps WHERE TabId = @tabId AND Step > @current;";
            command.Parameters.AddWithValue("@tabId", tabId);
            command.Parameters.AddWithValue("@current", currentStep);
            command.ExecuteNonQuery();

            var next = currentStep + 1;
            command.CommandText = """
                INSERT INTO InkSteps (TabId, Step, Data, CreatedAt) VALUES (@tabId, @step, @data, @createdAt);
                UPDATE Tabs SET CurrentInkStep = @step, UpdatedAt = @updatedAt WHERE Id = @tabId;
                """;
            command.Parameters.Clear();
            command.Parameters.AddWithValue("@tabId", tabId);
            command.Parameters.AddWithValue("@step", next);
            command.Parameters.AddWithValue("@data", data);
            command.Parameters.AddWithValue("@createdAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("@updatedAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
            transaction.Commit();
            return next;
        }
    }

    public void SetInkStep(long tabId, int step)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "UPDATE Tabs SET CurrentInkStep = @step, UpdatedAt = @updatedAt WHERE Id = @tabId;";
            command.Parameters.AddWithValue("@tabId", tabId);
            command.Parameters.AddWithValue("@step", step);
            command.Parameters.AddWithValue("@updatedAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
    }

    public void ClearInk(long tabId)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM InkSteps WHERE TabId = @tabId;";
            command.Parameters.AddWithValue("@tabId", tabId);
            command.ExecuteNonQuery();
            command.CommandText = "UPDATE Tabs SET CurrentInkStep = -1, UpdatedAt = @updatedAt WHERE Id = @tabId;";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("@tabId", tabId);
            command.Parameters.AddWithValue("@updatedAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public List<NoteObject> LoadNoteObjects(long noteId)
    {
        lock (_gate)
        {
            var result = new List<NoteObject>();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT Id, NoteId, Kind, X, Y, Width, Height, Z, Data, Payload
                FROM NoteObjects WHERE NoteId = @noteId ORDER BY Z ASC, Id ASC;
                """;
            command.Parameters.AddWithValue("@noteId", noteId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new NoteObject
                {
                    Id = reader.GetInt64(0),
                    NoteId = reader.GetInt64(1),
                    Kind = reader.GetString(2),
                    X = reader.GetDouble(3),
                    Y = reader.GetDouble(4),
                    Width = reader.GetDouble(5),
                    Height = reader.GetDouble(6),
                    Z = reader.GetInt32(7),
                    Data = reader.IsDBNull(8) ? null : (byte[])reader.GetValue(8),
                    Payload = reader.IsDBNull(9) ? null : reader.GetString(9),
                });
            }
            return result;
        }
    }

    public void InsertNoteObject(NoteObject item)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO NoteObjects (NoteId, Kind, X, Y, Width, Height, Z, Data, Payload)
                VALUES (@noteId, @kind, @x, @y, @width, @height, @z, @data, @payload);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("@noteId", item.NoteId);
            command.Parameters.AddWithValue("@kind", item.Kind);
            command.Parameters.AddWithValue("@x", item.X);
            command.Parameters.AddWithValue("@y", item.Y);
            command.Parameters.AddWithValue("@width", item.Width);
            command.Parameters.AddWithValue("@height", item.Height);
            command.Parameters.AddWithValue("@z", item.Z);
            command.Parameters.AddWithValue("@data", (object?)item.Data ?? DBNull.Value);
            command.Parameters.AddWithValue("@payload", (object?)item.Payload ?? DBNull.Value);
            item.Id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void UpdateNoteObject(NoteObject item)
    {
        if (item.Id <= 0) return;
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE NoteObjects SET X = @x, Y = @y, Width = @width, Height = @height,
                    Z = @z, Data = @data, Payload = @payload
                WHERE Id = @id;
                """;
            command.Parameters.AddWithValue("@x", item.X);
            command.Parameters.AddWithValue("@y", item.Y);
            command.Parameters.AddWithValue("@width", item.Width);
            command.Parameters.AddWithValue("@height", item.Height);
            command.Parameters.AddWithValue("@z", item.Z);
            command.Parameters.AddWithValue("@data", (object?)item.Data ?? DBNull.Value);
            command.Parameters.AddWithValue("@payload", (object?)item.Payload ?? DBNull.Value);
            command.Parameters.AddWithValue("@id", item.Id);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteNoteObject(long id)
    {
        if (id <= 0) return;
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM NoteObjects WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteNoteObjects(long noteId)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM NoteObjects WHERE NoteId = @noteId;";
            command.Parameters.AddWithValue("@noteId", noteId);
            command.ExecuteNonQuery();
        }
    }

    public Dictionary<string, string> LoadSettings()
    {
        lock (_gate)
        {
            var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT Key, Value FROM Settings;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                settings[reader.GetString(0)] = reader.GetString(1);
            return settings;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Settings (Key, Value) VALUES (@key, @value)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
                """;
            command.Parameters.AddWithValue("@key", key);
            command.Parameters.AddWithValue("@value", value);
            command.ExecuteNonQuery();
        }
    }

    public void SetSettings(IReadOnlyDictionary<string, string> values)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Settings (Key, Value) VALUES (@key, @value)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
                """;
            var keyParameter = command.Parameters.Add("@key", SqliteType.Text);
            var valueParameter = command.Parameters.Add("@value", SqliteType.Text);
            foreach (var pair in values)
            {
                keyParameter.Value = pair.Key;
                valueParameter.Value = pair.Value;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    private static void AddCommonParameters(SqliteCommand command, Note note)
    {
        command.Parameters.AddWithValue("@title", note.Title);
        command.Parameters.AddWithValue("@plain", note.PlainText);
        command.Parameters.AddWithValue("@content", note.Content ?? Array.Empty<byte>());
        command.Parameters.AddWithValue("@hasImage", note.HasImage ? 1 : 0);
        AddNullableBlob(command, "@thumbnail", note.ThumbnailBytes);
        command.Parameters.AddWithValue("@x", note.X);
        command.Parameters.AddWithValue("@y", note.Y);
        command.Parameters.AddWithValue("@width", note.Width);
        command.Parameters.AddWithValue("@height", note.Height);
        command.Parameters.AddWithValue("@opacity", note.Opacity);
        command.Parameters.AddWithValue("@topmost", note.Topmost ? 1 : 0);
        command.Parameters.AddWithValue("@sortOrder", note.SortOrder);
        command.Parameters.AddWithValue("@isOpen", note.IsOpen ? 1 : 0);
        command.Parameters.AddWithValue("@color", note.Color);
        command.Parameters.AddWithValue("@createdAt", note.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@updatedAt", note.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@tabId", note.TabId);
        command.Parameters.AddWithValue("@canvasX", note.CanvasX);
        command.Parameters.AddWithValue("@canvasY", note.CanvasY);
        command.Parameters.AddWithValue("@canvasWidth", note.CanvasWidth);
        command.Parameters.AddWithValue("@canvasHeight", note.CanvasHeight);
        command.Parameters.AddWithValue("@canvasZ", note.CanvasZ);
        command.Parameters.AddWithValue("@toolbarHidden", note.ToolbarHidden ? 1 : 0);
    }

    private static void AddNullableBlob(SqliteCommand command, string name, byte[]? bytes)
    {
        var parameter = command.Parameters.Add(name, SqliteType.Blob);
        parameter.Value = bytes is null || bytes.Length == 0 ? DBNull.Value : bytes;
    }

    private static DateTime ParseDate(string value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : DateTime.UtcNow;

    private void Execute(string sql)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    public void InsertTrash(TrashRecord record)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Trash (Kind, Name, OriginalTabId, DeletedAt, Payload)
                VALUES (@kind, @name, @tabId, @deletedAt, @payload);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("@kind", record.Kind);
            command.Parameters.AddWithValue("@name", record.Name);
            command.Parameters.AddWithValue("@tabId", record.OriginalTabId);
            command.Parameters.AddWithValue("@deletedAt", record.DeletedAt.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("@payload", record.Payload);
            record.Id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public List<TrashRecord> LoadTrash()
    {
        lock (_gate)
        {
            var result = new List<TrashRecord>();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Kind, Name, OriginalTabId, DeletedAt, Payload
                FROM Trash ORDER BY DeletedAt DESC, Id DESC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new TrashRecord
                {
                    Id = reader.GetInt64(0),
                    Kind = reader.GetString(1),
                    Name = reader.GetString(2),
                    OriginalTabId = reader.GetInt64(3),
                    DeletedAt = ParseDate(reader.GetString(4)),
                    Payload = (byte[])reader[5]
                });
            }
            return result;
        }
    }

    public TrashRecord? GetTrash(long id)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Kind, Name, OriginalTabId, DeletedAt, Payload
                FROM Trash WHERE Id = @id LIMIT 1;
                """;
            command.Parameters.AddWithValue("@id", id);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            return new TrashRecord
            {
                Id = reader.GetInt64(0),
                Kind = reader.GetString(1),
                Name = reader.GetString(2),
                OriginalTabId = reader.GetInt64(3),
                DeletedAt = ParseDate(reader.GetString(4)),
                Payload = (byte[])reader[5]
            };
        }
    }

    public void DeleteTrash(long id)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM Trash WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }
    }

    public int PurgeTrashBefore(DateTime cutoffUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM Trash WHERE DeletedAt < @cutoff;";
            command.Parameters.AddWithValue("@cutoff", cutoffUtc.ToString("O", CultureInfo.InvariantCulture));
            return command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Close();
            _connection.Dispose();
        }
    }
}
