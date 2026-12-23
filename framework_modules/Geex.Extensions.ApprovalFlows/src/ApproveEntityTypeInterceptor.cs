using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using Geex.Gql;
using Geex.Gql.Types;

using HotChocolate.Configuration;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Definitions;

namespace Geex.Extensions.ApprovalFlows
{
    public class ApproveEntityTypeInterceptor : TypeInterceptor
    {
        public Dictionary<Type, (Type implementation, string entityName)> PatchedEntities = new Dictionary<Type, (Type implementation, string entityName)>();
        private readonly List<ObjectTypeDefinition> _mutationDefinitions = new();

        public override void OnAfterCompleteName(ITypeCompletionContext completionContext, DefinitionBase definition)
        {
            if (definition is ObjectTypeDefinition objectDefinition &&
                typeof(Mutation).IsAssignableFrom(objectDefinition.RuntimeType))
            {
                _mutationDefinitions.Add(objectDefinition);
            }
            base.OnAfterCompleteName(completionContext, definition);
        }

        public override void OnBeforeCompleteTypes()
        {
            foreach (var definition in _mutationDefinitions)
            {
                ProcessApprovalMutations(definition);
            }
            _mutationDefinitions.Clear();
            base.OnBeforeCompleteTypes();
        }

        /// <inheritdoc />
        public override void OnAfterMergeTypeExtensions()
        {
            var hasApproveMutationTypes = GeexModule.RootTypes.Where(x => x.IsAssignableTo<IHasApproveMutation>());
            foreach (var rootType in hasApproveMutationTypes)
            {
                var runtimeType = rootType;
                var approveMutationType = runtimeType.GetInterfaces().First(x => x.Name.StartsWith(
                    $"{nameof(IHasApproveMutation)}`1"));
                var entityType = approveMutationType.GenericTypeArguments[0];
                var entityName = entityType.Name;
                if (entityName.Length > 1 && entityName[0] == 'I' && char.IsUpper(entityName[1]))
                {
                    entityName = entityName[1..];
                }
                PatchedEntities.TryAdd(approveMutationType, (runtimeType, entityName));
            }
            base.OnAfterMergeTypeExtensions();
        }

        private void ProcessApprovalMutations(ObjectTypeDefinition objectTypeDefinition)
        {
            foreach (var (mutationExtType, data) in PatchedEntities)
            {
                var (implementation, entityName) = data;
                var methods = mutationExtType
                    .GetMethods()
                    .Where(m => m.GetParameters() is { Length: 3 } parameters
                                && parameters[0].ParameterType == typeof(RevisionTarget[])
                                && parameters[2].ParameterType == typeof(IUnitOfWork))
                    .ToList();
                foreach (var method in methods)
                {
                    var capturedMethod = method;
                    var fieldName = $"{capturedMethod.Name.ToCamelCase()}{entityName}";
                    var fieldDefinition = objectTypeDefinition.Fields.FirstOrDefault(x => x.Name == fieldName);
                    if (fieldDefinition == null)
                    {
                        fieldDefinition = new ObjectFieldDefinition(fieldName);
                        objectTypeDefinition.Fields.Add(fieldDefinition);
                    }
                    fieldDefinition.Type = TypeReference.Parse("Boolean");
                    fieldDefinition.Resolver = async (context) =>
                        {
                            var instance = context.Service(implementation);
                            return await (capturedMethod.Invoke(instance, [
                                context.ArgumentValue<RevisionTarget[]>("targets"), context.ArgumentValue<string>("remark"),
                                context.Service<IUnitOfWork>()
                            ]) as Task<bool>);
                        };
                    fieldDefinition.Arguments.Clear();
                    fieldDefinition.Arguments.Add(new InputFieldDefinition("targets", type: TypeReference.Parse("[RevisionTargetInput!]!")));
                    fieldDefinition.Arguments.Add(new InputFieldDefinition("remark", type: TypeReference.Parse("String")));
                    fieldDefinition.ContextData[GeexTypeInterceptor.RootFieldDeclaringTypeKey] = implementation;
                }
            }
        }
    }
}
