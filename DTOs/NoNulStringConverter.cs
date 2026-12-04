using System.Text.Json;
using System.Text.Json.Serialization;

namespace cardvoz_api.DTOs;

/// <summary>
/// Tira o caractere NUL de todo texto recebido. O PostgreSQL não aceita NUL em texto:
/// um arquivo UTF-16 lido como UTF-8 no site virava fichas com NUL entre as letras,
/// a gravação dava erro 500 e a fila do site ficava tentando o mesmo item para sempre.
/// </summary>
public sealed class NoNulStringConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString()?.Replace("\0", "");

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
