using HotChocolate.Types;

using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Geex.Extensions.Settings.Core.Handlers;

namespace Geex.Extensions.Settings.Core;

public partial class Setting
{
    public class SettingBsonConfig : BsonConfig<Setting>
    {
        internal static IndexKeysDefinition<Setting> OverrideKey(IndexKeysDefinitionBuilder<Setting> keys) =>
            keys.Ascending(x => x.Scope).Ascending(x => x.ScopedKey).Ascending(x => x.Name);

        protected override void Map(BsonClassMap<Setting> map, BsonIndexConfig<Setting> indexConfig)
        {
            map.Inherit<ISetting>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(OverrideKey, options => options.Unique = true);
        }
    }

    public class SettingGqlConfig : GqlConfig.Object<Setting>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<Setting> descriptor)
        {
            descriptor.BindFieldsImplicitly();
            descriptor.Implements<InterfaceType<ISetting>>();
            descriptor.Field("canRestoreTenantInheritance").Type<NonNullType<BooleanType>>()
                .Resolve(context => context.Service<SettingHandler>().CanRestoreTenantInheritance(context.Parent<Setting>().Name));

            descriptor.Field(x => x.Id).Resolve(x =>
            {
                var setting = x.Parent<Setting>();
                if (string.IsNullOrEmpty(setting.Id))
                {
                    return $"{setting.Name}@{setting.Scope}{(string.IsNullOrEmpty(setting.ScopedKey) ? "" : "@" + setting.ScopedKey)}";
                }
                return setting.Id;
            }).Type<NonNullType<StringType>>();
            //descriptor.Field(x => x.ValidScopes);
            //descriptor.Field(x => x.ScopedKey);
            //descriptor.Field(x => x.Name);
            //descriptor.Field(x => x.Value);
        }
    }
}
