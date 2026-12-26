using System;
using System.Collections.Generic;
using System.Linq;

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
                var (contract, entityName) = Extensions.ApprovalContract(rootType);
                PatchedEntities.TryAdd(contract, (rootType, entityName));
            }
            base.OnAfterMergeTypeExtensions();
        }

        private void ProcessApprovalMutations(ObjectTypeDefinition objectTypeDefinition)
        {
            foreach (var (implementation, entityName) in PatchedEntities.Values)
            {
                foreach (var action in Enum.GetValues<DirectApprovalAction>())
                {
                    var fieldName = $"{action.ToString().ToCamelCase()}{entityName}";
                    var fieldDefinition = objectTypeDefinition.Fields.FirstOrDefault(x => x.Name == fieldName);
                    if (fieldDefinition == null)
                    {
                        fieldDefinition = new ObjectFieldDefinition(fieldName);
                        objectTypeDefinition.Fields.Add(fieldDefinition);
                    }
                    fieldDefinition.Type = TypeReference.Parse("Boolean");
                    fieldDefinition.Resolver = async context =>
                        await ((IHasApproveMutation)context.Service(implementation)).ExecuteAsync(
                            context.Service<IUnitOfWork>(), action, context.ArgumentValue<RevisionTarget[]>("targets"),
                            context.ArgumentValue<string?>("remark"), context.RequestAborted);
                    fieldDefinition.Arguments.Clear();
                    fieldDefinition.Arguments.Add(new InputFieldDefinition("targets", type: TypeReference.Parse("[RevisionTargetInput!]!")));
                    fieldDefinition.Arguments.Add(new InputFieldDefinition("remark", type: TypeReference.Parse("String")));
                    fieldDefinition.ContextData[GeexTypeInterceptor.RootFieldDeclaringTypeKey] = implementation;
                }
            }
        }
    }
}
