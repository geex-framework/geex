using System;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Geex.Gql.Types;

using HotChocolate.Types;

namespace Geex.Extensions.ApprovalFlows
{
    public static class Extensions
    {

        public static IObjectFieldDescriptor Field<TMutation>(this IObjectTypeDescriptor<TMutation> descriptor,
            Expression<Func<IHasApproveMutation, Task<bool>>> propertyOrMethod) where TMutation : MutationExtension<TMutation>, IHasApproveMutation
        {
            var hasApproveMutationType = typeof(TMutation).GetInterface($"{nameof(IHasApproveMutation)}`1");
            var entityType = hasApproveMutationType.GenericTypeArguments[0];
            var entityName = entityType.Name;
            if (entityName.Length > 1 && entityName[0] == 'I' && char.IsUpper(entityName[1]))
            {
                entityName = entityName[1..];
            }
            var propName = propertyOrMethod.Body.As<MethodCallExpression>().Method.Name.ToCamelCase() + entityName;
            return descriptor.Field(propName).Type<BooleanType>();
        }
    }
}
