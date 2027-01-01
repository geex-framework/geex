using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using Geex.Gql.Extensions;
using Geex.Gql.Types;

using Microsoft.Extensions.DependencyInjection;

using HotChocolate;
using HotChocolate.Configuration;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Definitions;
using HotChocolate.Types.Helpers;

using Microsoft.Extensions.Logging;

using MongoDB.Entities;

using Open.Collections;

namespace Geex.Gql
{
    public class GeexTypeInterceptor(ILogger<GeexTypeInterceptor> _logger) : TypeInterceptor
    {
        #region Static Configuration

        public const string RootFieldDeclaringTypeKey = "Geex.RootFieldDeclaringType";
        public static HashSet<Type> IgnoredTypes { get; } = new HashSet<Type>();
        public static HashSet<KeyValuePair<Type, Type>> OneOfConfigs { get; } = new HashSet<KeyValuePair<Type, Type>>();
        public Dictionary<Type, (Type implementation, string entityName)> PatchedDeleteMutationEntities { get; } = new Dictionary<Type, (Type implementation, string entityName)>();

        private static readonly MethodInfo AddObjectTypeMethod = typeof(SchemaBuilderExtensions).GetMethods()
            .First(x => x is { Name: nameof(SchemaBuilderExtensions.AddObjectType), ContainsGenericParameters: true } &&
                       x.GetParameters().Length > 1);

        private static readonly List<string> SpecialExtensionFieldNames = new List<string>
        {
            nameof(ObjectTypeExtension.Kind),
            nameof(ObjectTypeExtension.Scope),
            nameof(ObjectTypeExtension.Name),
            nameof(ObjectTypeExtension.Description),
            nameof(ObjectTypeExtension.ContextData)
        }.Select(x => x.ToCamelCase()).ToList();

        public static Dictionary<Type, List<Type>> OneOfConfigsDictionary =>
            OneOfConfigs.GroupBy(x => x.Key).ToDictionary(x => x.Key, x => x.Select(y => y.Value).ToList());

        #endregion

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
            // Generate root fields after extension merging and before per-type policy interceptors.
            foreach (var definition in _mutationDefinitions)
            {
                ProcessDeleteMutations(definition);
            }
            _mutationDefinitions.Clear();
            base.OnBeforeCompleteTypes();
        }

        public override void OnAfterMergeTypeExtensions()
        {
            // Process IHasDeleteMutation types
            var hasDeleteMutationTypes = GeexModule.RootTypes.Where(x => x.IsAssignableTo<IHasDeleteMutation>());
            foreach (var rootType in hasDeleteMutationTypes)
            {
                var runtimeType = rootType;
                var deleteMutationType = runtimeType.GetInterfaces().FirstOrDefault(x => x.Name.StartsWith(
                    $"{nameof(IHasDeleteMutation)}`1"));

                if (deleteMutationType != null)
                {
                    var entityType = deleteMutationType.GenericTypeArguments[0];
                    var entityName = entityType.Name;
                    if (entityName.StartsWith("I") && char.IsUpper(entityName[1]))
                    {
                        entityName = entityName[1..];
                    }
                    PatchedDeleteMutationEntities.TryAdd(deleteMutationType, (runtimeType, entityName));
                }
            }

            base.OnAfterMergeTypeExtensions();
        }

        public override void OnCreateSchemaError(IDescriptorContext context, Exception error)
        {
            base.OnCreateSchemaError(context, error);
        }

        public override void OnBeforeCompleteType(ITypeCompletionContext completionContext, DefinitionBase definition)
        {
            switch (definition)
            {
                case InputObjectTypeDefinition inputDef:
                    ProcessInputObjectType(completionContext, inputDef);
                    break;
                case ObjectTypeDefinition objectDef:
                    ProcessObjectType(completionContext, objectDef);
                    break;
            }

            base.OnBeforeCompleteType(completionContext, definition);
        }

        #region Private Methods

        private void ProcessInputObjectType(ITypeCompletionContext completionContext, InputObjectTypeDefinition definition)
        {
            var runtimeType = definition.RuntimeType;

            ProcessOneOfConfiguration(completionContext, definition, runtimeType);
            ProcessInputFieldDefaults(completionContext, definition, runtimeType);
            ProcessLegacyRevisionNullability(completionContext, definition, runtimeType);
            ProcessLegacyInputFieldVisibility(completionContext, definition, runtimeType);
        }

        private static void ProcessLegacyInputFieldVisibility(ITypeCompletionContext completionContext,
            InputObjectTypeDefinition definition, Type runtimeType)
        {
            if (runtimeType.FullName != "Geex.Extensions.Identity.Requests.EditUserRequest" ||
                completionContext.Services.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true) return;
            var username = definition.Fields.FirstOrDefault(x => x.Name == "username");
            if (username != null) username.Ignore = true;
        }

        // pims 壳 3：PIMS 宿主（注册 LegacyIdentityBehaviorOptions）的 revision 输入字段按旧契约可空，
        // 由处理器以当前实体版本补齐；Geex 宿主保持 V11 required 非空 schema（并发安全契约不变）。
        private void ProcessLegacyRevisionNullability(ITypeCompletionContext completionContext,
            InputObjectTypeDefinition definition, Type runtimeType)
        {
            if (runtimeType.FullName is not ("Geex.Extensions.ApprovalFlows.Requests.ApproveApprovalFlowNodeRequest"
                or "Geex.Extensions.ApprovalFlows.Requests.EditApprovalFlowRequest"
                or "Geex.Extensions.Messaging.Requests.DeleteMessageDistributionsRequest"
                or "Geex.Extensions.Messaging.Requests.DeleteMessageRequest"
                or "Geex.Extensions.Identity.Requests.SetRoleDefaultRequest")) return;
            if (completionContext.Services.GetService<LegacyIdentityBehaviorOptions>()?.Enabled != true) return;
            var fieldNames = runtimeType.FullName == "Geex.Extensions.Identity.Requests.SetRoleDefaultRequest"
                ? new[] { "revision", "defaultRoleRevision" } : new[] { "revision" };
            foreach (var fieldName in fieldNames)
            {
                var field = definition.Fields.FirstOrDefault(x => x.Name == fieldName);
                if (field != null) field.Type = completionContext.TypeInspector.MarkTypeRefNullable(field.Type);
            }
        }

        private void ProcessOneOfConfiguration(ITypeCompletionContext completionContext,
            InputObjectTypeDefinition definition, Type runtimeType)
        {
            if (!OneOfConfigsDictionary.TryGetValue(runtimeType, out var subTypes))
                return;

            foreach (var subType in subTypes)
            {
                var newField = new InputFieldDefinition(
                    subType.Name.ToCamelCase(),
                    type: completionContext.TypeInspector.GetInputTypeRef(subType));
                definition.Fields.Add(newField);
            }

            definition.AddDirective("oneOf", completionContext.TypeInspector);
        }

        private void ProcessInputFieldDefaults(ITypeCompletionContext completionContext,
            InputObjectTypeDefinition definition, Type runtimeType)
        {
            var ctor = runtimeType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(x => x.GetParameters().Length == 0);
            if (ctor != null)
            {
                var instance = ctor.Invoke([]);

                foreach (var field in definition.Fields)
                {
                    // The uninitialized CLR value of a required property is not an input default.
                    if (field.Property?.IsDefined(typeof(RequiredMemberAttribute), inherit: false) == true) continue;
                    var value = field.Property?.GetValue(instance);
                    // An omitted Optional<T> must not become a GraphQL default literal.
                    if (value is IOptional optional)
                    {
                        if (!optional.HasValue) continue;
                        value = optional.Value;
                    }

                    if (value != field.RuntimeDefaultValue)
                    {
                        field.Type = completionContext.TypeInspector.MarkTypeRefNullable(field.Type);

                        if (field.DefaultValue == null && value != null)
                            field.DefaultValue = Utils.CreateValueNode(value);
                    }
                }
            }
            else
            {
                var message = $"Error occurred while creating instance of '{runtimeType}', please setup a parameterless ctor for input type for nullable inference.";
                _logger.LogError(message);
            }
        }

        private void ProcessObjectType(ITypeCompletionContext completionContext, ObjectTypeDefinition definition)
        {
            var runtimeType = definition.RuntimeType;

            if (IsSpecialType(runtimeType))
            {
                IgnoreSpecialExtensionFields(definition);
            }
            else if (runtimeType.IsAssignableTo<IEntityBase>())
            {
                IgnoreEntityMethods(definition);
            }

            ProcessArgumentDefaults(completionContext, definition);
        }

        private static bool IsSpecialType(Type type)
        {
            return type.Name is nameof(Mutation) or nameof(Query) or nameof(Subscription);
        }

        private void IgnoreSpecialExtensionFields(ObjectTypeDefinition definition)
        {
            var fieldsToIgnore = definition.Fields.Where(x => SpecialExtensionFieldNames.Contains(x.Name));
            foreach (var field in fieldsToIgnore)
            {
                field.Ignore = true;
            }
        }

        private void IgnoreEntityMethods(ObjectTypeDefinition definition)
        {
            //var specialMethods = definition.RuntimeType.GetMethods().Where(x => !x.IsSpecialName);
            //var fieldsToIgnore = definition.Fields.IntersectBy(specialMethods, x => x.Member);

            //foreach (var field in fieldsToIgnore)
            //{
            //    field.Ignore = true;
            //}
        }

        private void ProcessDeleteMutations(ObjectTypeDefinition definition)
        {
            foreach (var (mutationExtType, data) in PatchedDeleteMutationEntities)
            {
                var (implementation, entityName) = data;
                var deleteMethod = mutationExtType?.GetMethod(nameof(IHasDeleteMutation<IEntityBase>.Delete));

                if (deleteMethod != null)
                {
                    var fieldName = $"delete{entityName}";
                    var fieldDefinition = definition.Fields.FirstOrDefault(x => x.Name == fieldName);
                    if (fieldDefinition == null)
                    {
                        fieldDefinition = new ObjectFieldDefinition(fieldName);
                        definition.Fields.Add(fieldDefinition);
                    }
                    fieldDefinition.Type = TypeReference.Parse("Boolean");
                    fieldDefinition.Resolver = async (context) =>
                        {
                            var ids = context.ArgumentValue<string[]>("ids");
                            var uow = context.Service<IUnitOfWork>();

                            var instance = context.Service(implementation);
                            return await (deleteMethod.Invoke(instance, [ids, uow]) as Task<bool>);
                        };
                    fieldDefinition.ContextData[RootFieldDeclaringTypeKey] = implementation;
                    fieldDefinition.Arguments.Clear();
                    fieldDefinition.Arguments.Add(new InputFieldDefinition("ids", type: TypeReference.Parse("[String!]!")));
                }
            }
        }

        private void ProcessArgumentDefaults(ITypeCompletionContext completionContext, ObjectTypeDefinition definition)
        {
            foreach (var field in definition.Fields)
            {
                foreach (var argument in field.Arguments)
                {
                    if (argument.Parameter?.HasDefaultValue == true)
                    {
                        argument.Type = completionContext.TypeInspector.MarkTypeRefNullable(argument.Type);

                        if (argument.Parameter.DefaultValue != argument.RuntimeDefaultValue)
                        {
                            argument.DefaultValue = Utils.CreateValueNode(argument.Parameter.DefaultValue);
                        }
                    }
                }
            }
        }
        #endregion
    }
}
