using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StickyTools.App.Models;

/// <summary>An object floating on top of a note: a picture or a table.</summary>
public sealed class NoteObject
{
    public long Id { get; set; }
    public long NoteId { get; set; }
    public string Kind { get; set; } = "image";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 240;
    public double Height { get; set; } = 180;
    public int Z { get; set; }

    /// <summary>PNG bytes for image objects.</summary>
    public byte[]? Data { get; set; }

    /// <summary>JSON payload for table objects.</summary>
    public string? Payload { get; set; }

    public bool IsImage => string.Equals(Kind, "image", StringComparison.OrdinalIgnoreCase);
    public bool IsTable => string.Equals(Kind, "table", StringComparison.OrdinalIgnoreCase);
}

public sealed class TableCellModel
{
    public int Row { get; set; }
    public int Column { get; set; }
    public int RowSpan { get; set; } = 1;
    public int ColumnSpan { get; set; } = 1;
    public string Text { get; set; } = string.Empty;
}

public sealed class TableModel
{
    public List<double> Columns { get; set; } = new();
    public List<double> Rows { get; set; } = new();
    public List<TableCellModel> Cells { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static TableModel? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<TableModel>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static TableModel Create(int rows, int columns, double columnWidth = 96, double rowHeight = 32)
    {
        var model = new TableModel();
        for (var c = 0; c < columns; c++) model.Columns.Add(columnWidth);
        for (var r = 0; r < rows; r++) model.Rows.Add(rowHeight);
        for (var r = 0; r < rows; r++)
        for (var c = 0; c < columns; c++)
            model.Cells.Add(new TableCellModel { Row = r, Column = c });
        return model;
    }

    public TableCellModel? CellAt(int row, int column) =>
        Cells.Find(cell => cell.Row == row && cell.Column == column);

    /// <summary>The cell whose merged area covers the given grid position.</summary>
    public TableCellModel? CellCovering(int row, int column)
    {
        foreach (var cell in Cells)
        {
            if (row >= cell.Row && row < cell.Row + Math.Max(1, cell.RowSpan) &&
                column >= cell.Column && column < cell.Column + Math.Max(1, cell.ColumnSpan))
                return cell;
        }
        return null;
    }

    public void EnsureGrid(int rows, int columns)
    {
        while (Columns.Count < columns) Columns.Add(96);
        while (Rows.Count < rows) Rows.Add(32);
        for (var r = 0; r < Rows.Count; r++)
        for (var c = 0; c < Columns.Count; c++)
            if (CellCovering(r, c) is null)
                Cells.Add(new TableCellModel { Row = r, Column = c });
    }

    public double TotalWidth()
    {
        var total = 0.0;
        foreach (var width in Columns) total += width;
        return total;
    }

    public double TotalHeight()
    {
        var total = 0.0;
        foreach (var height in Rows) total += height;
        return total;
    }
}
