using System;

using Geex.Gql;

// ReSharper disable once CheckNamespace
namespace HotChocolate.Types;

public static class ObjectFieldExtensions
{
    internal const string RedactedFields = "Geex.RedactedLogFields";

    /// <summary>Mask these field names in request and response logs for this root operation.</summary>
    public static IObjectFieldDescriptor RedactLogFields(this IObjectFieldDescriptor field, params string[] names)
    {
        field.Extend().Definition.ContextData[RedactedFields] = names;
        return field;
    }

    extension(IOutputField outputField)
    {
        public GeexFeatures GeexFeatures => new(outputField.ContextData);
    }

    public static bool IsSystemOrIntrospectionField(this IObjectField field) =>
        field.Name is "_" ||
        field.IsIntrospectionField ||
        field.Name.StartsWith("__", StringComparison.Ordinal);
}
