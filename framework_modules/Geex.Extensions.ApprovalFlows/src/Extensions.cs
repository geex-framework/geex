using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Geex.Gql.Types;

using HotChocolate.Types;

namespace Geex.Extensions.ApprovalFlows
{
    public static class Extensions
    {
        internal static (Type Contract, string EntityName) ApprovalContract(Type mutation)
        {
            var contract = mutation.GetInterfaces().Single(x => x.IsGenericType &&
                x.GetGenericTypeDefinition() == typeof(IHasApproveMutation<>));
            var name = contract.GenericTypeArguments[0].Name;
            return (contract, name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]) ? name[1..] : name);
        }

        public static IObjectFieldDescriptor Field<TMutation>(this IObjectTypeDescriptor<TMutation> descriptor,
            Expression<Func<IApprovalMutationFields, Task<bool>>> propertyOrMethod) where TMutation : MutationExtension<TMutation>, IHasApproveMutation
        {
            var (_, entityName) = ApprovalContract(typeof(TMutation));
            var propName = propertyOrMethod.Body.As<MethodCallExpression>().Method.Name.ToCamelCase() + entityName;
            return descriptor.Field(propName).Type<BooleanType>();
        }
    }
}
