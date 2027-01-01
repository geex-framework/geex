using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Types;

namespace Geex.Json
{
    public class ValueNodeJsonConverter : JsonConverter<IValueNode>
    {
        /// <inheritdoc />
        public override bool CanConvert(Type typeToConvert)
        {
            return typeToConvert.IsAssignableTo<IValueNode>();
        }

        public override IValueNode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            throw new NotSupportedException();
        }

        public override void Write(Utf8JsonWriter writer, IValueNode value, JsonSerializerOptions options)
        {
            switch (value.Value)
            {
                case List<ObjectFieldNode> fieldList:
                    writer.WriteStartObject();
                    foreach (var fieldNode in fieldList)
                    {
                        writer.WritePropertyName(fieldNode.Name.Value);
                        JsonSerializer.Serialize(writer, fieldNode.Value, options);
                    }
                    writer.WriteEndObject();
                    break;
                case List<IValueNode> valueNodes:
                    writer.WriteStartArray();
                    foreach (var valueNode in valueNodes)
                    {
                        JsonSerializer.Serialize(writer, valueNode, options);
                    }
                    writer.WriteEndArray();
                    break;
                case ListValueNode nestedFieldList:
                    writer.WriteStartArray();
                    foreach (var fieldList in nestedFieldList.Items)
                    {
                        JsonSerializer.Serialize(writer, fieldList, options);
                    }
                    writer.WriteEndArray();
                    break;
                case ObjectFieldNode { Value: FileValueNode fileValue }:
                    writer.WriteStringValue($"<file:{fileValue.Value.Name}, size:{fileValue.Value.Length}>");
                    break;
                case IValueNode valueNode:
                    JsonSerializer.Serialize(writer, valueNode.Value, options);
                    break;
                default:
                    if (value.TryGetValueKind(out var valueKind))
                    {
                        switch (valueKind)
                        {
                            case ValueKind.String:
                                JsonSerializer.Serialize(writer, value.Value, options);
                                break;
                            case ValueKind.Integer:
                                WriteIntegerValue(writer, value.Value?.ToString());
                                break;
                            case ValueKind.Float:
                                WriteFloatValue(writer, value.Value?.ToString());
                                break;
                            case ValueKind.Boolean:
                                JsonSerializer.Serialize(writer, bool.Parse(value.Value.ToString()), options);
                                break;
                            default:
                                JsonSerializer.Serialize(writer, value.Value, options);
                                break;
                        }
                    }
                    break;
            }
        }

        private static void WriteIntegerValue(Utf8JsonWriter writer, string? raw)
        {
            if (int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var intValue))
            {
                JsonSerializer.Serialize(writer, intValue);
            }
            else if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var longValue))
            {
                JsonSerializer.Serialize(writer, longValue);
            }
            else if (decimal.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var decValue))
            {
                JsonSerializer.Serialize(writer, decValue);
            }
            else if (!string.IsNullOrWhiteSpace(raw))
            {
                writer.WriteRawValue(raw);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        private static void WriteFloatValue(Utf8JsonWriter writer, string? raw)
        {
            if (decimal.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var decValue))
            {
                JsonSerializer.Serialize(writer, decValue);
            }
            else if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var doubleValue))
            {
                JsonSerializer.Serialize(writer, doubleValue);
            }
            else if (!string.IsNullOrWhiteSpace(raw))
            {
                writer.WriteRawValue(raw);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }

    public class VariableValueCollectionJsonConverter : JsonConverter<IVariableValueCollection>
    {
        /// <inheritdoc />
        public override bool CanConvert(Type typeToConvert)
        {
            return typeToConvert.IsAssignableTo<IVariableValueCollection>();
        }

        public override IVariableValueCollection Read(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options)
        {
            throw new NotSupportedException();
        }

        public override void Write(Utf8JsonWriter writer, IVariableValueCollection value,
            JsonSerializerOptions options)
        {
            writer.WriteStartObject();

            foreach (var variable in value)
            {
                writer.WritePropertyName(variable.Name);
                JsonSerializer.Serialize(writer, variable.Value, options);
            }

            writer.WriteEndObject();
        }
    }
}
