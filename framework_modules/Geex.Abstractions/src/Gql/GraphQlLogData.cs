using System;
using System.Collections.Generic;
using System.Linq;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;

namespace Geex;

// The response may contain aliases and variables may be named independently of the input field.
internal sealed class GraphQlLogData
{
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    internal string Query { get; }
    internal LogRedaction.Payload Protect(object data) => new(data, _names, _aliases);
    internal string ProtectJson(string json) => LogRedaction.Json(json, _names, aliases: _aliases);

    internal GraphQlLogData(DocumentNode document, OperationDefinitionNode operation, IObjectType? root)
    {
        var selected = document.WithDefinitions(document.Definitions
            .Where(d => d is not OperationDefinitionNode op || op.Name?.Value == operation.Name?.Value).ToArray());
        var nodes = Descendants(selected).ToArray();
        var fields = nodes.OfType<FieldNode>().ToArray();
        var pairedValues = new HashSet<ObjectFieldNode>(ReferenceEqualityComparer.Instance);
        foreach (var obj in nodes.OfType<ObjectValueNode>())
        {
            if (obj.Fields.Any(f => LogRedaction.IsLabel(f.Name.Value) &&
                (f.Value is VariableNode || f.Value is StringValueNode label && LogRedaction.IsSensitive(label.Value)
                 || f.Value is EnumValueNode key && LogRedaction.IsSensitive(key.Value))))
                foreach (var field in obj.Fields.Where(f => LogRedaction.IsValue(f.Name.Value))) pairedValues.Add(field);
        }
        if (root != null)
            foreach (var field in fields)
                if (root.Fields.TryGetField(field.Name.Value, out var definition) &&
                    definition.ContextData.TryGetValue(ObjectFieldExtensions.RedactedFields, out var value) &&
                    value is string[] names)
                    _names.UnionWith(names);
        if (fields.Any(f => f.Alias is not null))
        {
            var fragments = selected.Definitions.OfType<FragmentDefinitionNode>().ToDictionary(f => f.Name.Value);
            CollectAliases(operation.SelectionSet, "", fragments);
        }
        foreach (var node in nodes)
        {
            var input = node switch
            {
                ArgumentNode arg when Sensitive(arg.Name.Value) => arg.Value,
                ObjectFieldNode field when pairedValues.Contains(field) || Sensitive(field.Name.Value) => field.Value,
                _ => null
            };
            if (input is not null)
                foreach (var variable in Descendants(input).OfType<VariableNode>()) _names.Add(variable.Name.Value);
        }
        var mask = new StringValueNode(LogRedaction.Mask);
        var writer = SyntaxRewriter.Create(node => node switch
        {
            ArgumentNode arg when Sensitive(arg.Name.Value) => arg.WithValue(mask),
            ObjectFieldNode field when pairedValues.Contains(field) || Sensitive(field.Name.Value) => field.WithValue(mask),
            VariableDefinitionNode variable when variable.DefaultValue is not null && Sensitive(variable.Variable.Name.Value)
                => variable.WithDefaultValue(mask),
            _ => node
        });
        Query = writer.Rewrite(selected).ToString(false);
    }

    private void CollectAliases(SelectionSetNode selection, string path, IReadOnlyDictionary<string, FragmentDefinitionNode> fragments)
    {
        foreach (var item in selection.Selections)
        {
            if (item is FieldNode field)
            {
                var key = path + "/" + (field.Alias ?? field.Name).Value;
                if (field.Alias is not null)
                {
                    if (_aliases.TryGetValue(key, out var previous) && previous != field.Name.Value)
                        _names.Add(field.Alias.Value);
                    else
                        _aliases[key] = field.Name.Value;
                }
                if (field.SelectionSet is not null) CollectAliases(field.SelectionSet, key, fragments);
            }
            else if (item is InlineFragmentNode inline)
                CollectAliases(inline.SelectionSet, path, fragments);
            else if (item is FragmentSpreadNode spread && fragments.TryGetValue(spread.Name.Value, out var fragment))
                CollectAliases(fragment.SelectionSet, path, fragments);
        }
    }

    private bool Sensitive(string name) => LogRedaction.IsSensitive(name) || _names.Contains(name);

    private static IEnumerable<ISyntaxNode> Descendants(ISyntaxNode node)
    {
        yield return node;
        foreach (var child in node.GetNodes())
            foreach (var nested in Descendants(child)) yield return nested;
    }
}
