using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Godbert.Data;

sealed partial class Sheet
{
    static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    SheetJson? json;

    JsonObject JsonRow(RowKey key, CancellationToken ct) =>
        (json ??= new SheetJson(Fields.Select(f => (f.Column, f.Name)))).Row(data, (key.Row, key.Sub), ct);

    public string Json(RowKey key, CancellationToken ct) => JsonRow(key, ct).ToJsonString(Pretty);

    public void ExportJson(string file, RowKey? single, CancellationToken ct)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            using (
                var writer = new Utf8JsonWriter(
                    stream,
                    new() { Indented = single.HasValue, Encoder = Pretty.Encoder }
                )
            )
            {
                if (single is { } key)
                    JsonRow(key, ct).WriteTo(writer);
                else
                {
                    writer.WriteStartArray();
                    foreach (var k in Keys)
                    {
                        ct.ThrowIfCancellationRequested();
                        JsonRow(k, ct).WriteTo(writer);
                        if (writer.BytesPending >= 65536)
                            writer.Flush();
                    }
                    writer.WriteEndArray();
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, file, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
