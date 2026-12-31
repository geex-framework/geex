using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Geex;
using Geex.Migrations;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Geex.Extensions.ApprovalFlows.Core.Migrations;

/// <summary>
/// 审批租户隔离配套存量迁移（配合 c8539e17 ApprovalFlowTemplate/ApprovalFlowAssociation 加 ITenantFilteredEntity、
/// FlowSubmitGate 取消全局回落）：全部走 BsonDocument 原集合绕过拦截器，确定性 _id 保证重复执行幂等。
/// 1) ApprovalFlowTemplate 存量空 TenantCode 回填为 default；并为 pims-demo 复制一份模板（新 _id、TenantCode=pims-demo）。
/// 2) ApprovalFlowAssociation 删除旧唯一索引 Key+PreviousFlowId（BsonConfig 只增不删），按关联 FlowId 的 TenantCode 回填存量行。
/// 3) ApprovalFlowsFlowSubmitConfig 将 Global 值复制给尚无租户级配置的租户，保持原"未配置回落 Global"的有效值，避免空配置误判 useFlow=false 直过审批。
/// </summary>
public class _639610000000000000_approval_tenant_isolation_backfill : DbMigration
{
    public override long Number => 639610000000000000;

    private const string DefaultTenant = "default";
    private const string DemoTenant = "pims-demo";
    private const string FlowSubmitSettingName = "ApprovalFlowsFlowSubmitConfig";

    public override async Task UpgradeAsync(IUnitOfWork uow)
    {
        var db = uow.DbContext.DefaultDb;
        var session = uow.DbContext.Session;

        await BackfillTemplatesAsync(db, session);
        await BackfillAssociationsAndIndexAsync(db, session);
        await BackfillFlowSubmitSettingsAsync(db, session);
    }

    private static async Task BackfillTemplatesAsync(IMongoDatabase db, IClientSessionHandle? session)
    {
        var templates = db.GetCollection<BsonDocument>("ApprovalFlowTemplate");
        var nullTenant = Builders<BsonDocument>.Filter.Or(
            Builders<BsonDocument>.Filter.Eq("TenantCode", BsonNull.Value),
            Builders<BsonDocument>.Filter.Exists("TenantCode", false));
        await UpdateManyAsync(templates, nullTenant,
            Builders<BsonDocument>.Update.Set("TenantCode", DefaultTenant), session);

        var defaults = await FindAsync(templates, Builders<BsonDocument>.Filter.Eq("TenantCode", DefaultTenant), session);
        foreach (var source in defaults)
        {
            var copyId = DeterministicId($"approval-template:{source["_id"]}:pims-demo");
            if (await ExistsAsync(templates, Builders<BsonDocument>.Filter.Eq("_id", copyId), session)) continue;
            var clone = (BsonDocument)source.DeepClone();
            clone["_id"] = copyId;
            clone["TenantCode"] = DemoTenant;
            await InsertOneAsync(templates, clone, session);
        }
    }

    private static async Task BackfillAssociationsAndIndexAsync(IMongoDatabase db, IClientSessionHandle? session)
    {
        var associations = db.GetCollection<BsonDocument>("ApprovalFlowAssociation");

        using var cursor = await associations.Indexes.ListAsync();
        var indexes = await cursor.ToListAsync();
        foreach (var idx in indexes)
        {
            var name = idx["name"].AsString;
            if (name == "_id_") continue;
            if (!idx.TryGetValue("key", out var keyValue) || !keyValue.IsBsonDocument) continue;
            var key = keyValue.AsBsonDocument;
            if (key.ElementCount == 2 && key.TryGetValue("Key", out var k) && k.ToInt32() == 1
                && key.TryGetValue("PreviousFlowId", out var p) && p.ToInt32() == 1)
            {
                try
                {
                    await associations.Indexes.DropOneAsync(name);
                }
                catch (MongoCommandException ex) when (ex.Code == 27)
                {
                    // 并发重复执行时索引已被删除
                }
            }
        }

        var nullTenant = Builders<BsonDocument>.Filter.Or(
            Builders<BsonDocument>.Filter.Eq("TenantCode", BsonNull.Value),
            Builders<BsonDocument>.Filter.Exists("TenantCode", false));
        var missing = await FindAsync(associations, nullTenant, session);
        if (missing.Count == 0) return;

        var flows = await FindAsync(db.GetCollection<BsonDocument>("ApprovalFlow"),
            FilterDefinition<BsonDocument>.Empty, session);
        var flowTenantById = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var flow in flows)
        {
            var id = flow["_id"].ToString()!;
            flowTenantById[id] = flow.TryGetValue("TenantCode", out var tc) && !tc.IsBsonNull ? tc.AsString : null;
        }

        foreach (var group in missing.GroupBy(doc =>
                     doc.TryGetValue("FlowId", out var fid) && fid.IsString && flowTenantById.TryGetValue(fid.AsString, out var ft)
                         && !string.IsNullOrEmpty(ft) ? ft! : DefaultTenant))
        {
            var ids = group.Select(g => g["_id"]).ToList();
            await UpdateManyAsync(associations, Builders<BsonDocument>.Filter.In("_id", ids),
                Builders<BsonDocument>.Update.Set("TenantCode", group.Key), session);
        }
    }

    private static async Task BackfillFlowSubmitSettingsAsync(IMongoDatabase db, IClientSessionHandle? session)
    {
        var settings = db.GetCollection<BsonDocument>("Setting");
        var globalFilter = Builders<BsonDocument>.Filter.Eq("Name", FlowSubmitSettingName)
            & Builders<BsonDocument>.Filter.Eq("Scope", "Global");
        var globalList = await FindAsync(settings, globalFilter, session);
        if (globalList.Count == 0) return;
        var globalDoc = globalList[0];

        var tenantCodes = new HashSet<string>(StringComparer.Ordinal) { DefaultTenant, DemoTenant };
        var tenants = await FindAsync(db.GetCollection<BsonDocument>("Tenant"),
            FilterDefinition<BsonDocument>.Empty, session);
        foreach (var t in tenants)
        {
            if (t.TryGetValue("Code", out var code) && code.IsString && !string.IsNullOrWhiteSpace(code.AsString))
                tenantCodes.Add(code.AsString);
        }

        foreach (var code in tenantCodes)
        {
            var existingFilter = Builders<BsonDocument>.Filter.Eq("Name", FlowSubmitSettingName)
                & Builders<BsonDocument>.Filter.Eq("Scope", "Tenant")
                & Builders<BsonDocument>.Filter.Eq("ScopedKey", code);
            if (await ExistsAsync(settings, existingFilter, session)) continue;

            var id = DeterministicId($"approval-flow-submit-setting:{code}");
            if (await ExistsAsync(settings, Builders<BsonDocument>.Filter.Eq("_id", id), session)) continue;

            var clone = (BsonDocument)globalDoc.DeepClone();
            clone["_id"] = id;
            clone["Scope"] = "Tenant";
            clone["ScopedKey"] = code;
            await InsertOneAsync(settings, clone, session);
        }
    }

    private static BsonObjectId DeterministicId(string seed)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(seed));
        return new BsonObjectId(new ObjectId(hash.AsSpan(0, 12).ToArray()));
    }

    private static Task<bool> ExistsAsync(IMongoCollection<BsonDocument> col, FilterDefinition<BsonDocument> filter, IClientSessionHandle? session)
        => session != null
            ? col.Find(session, filter).Limit(1).AnyAsync()
            : col.Find(filter).Limit(1).AnyAsync();

    private static Task<List<BsonDocument>> FindAsync(IMongoCollection<BsonDocument> col, FilterDefinition<BsonDocument> filter, IClientSessionHandle? session)
        => session != null
            ? col.Find(session, filter).ToListAsync()
            : col.Find(filter).ToListAsync();

    private static Task<UpdateResult> UpdateManyAsync(IMongoCollection<BsonDocument> col, FilterDefinition<BsonDocument> filter,
        UpdateDefinition<BsonDocument> update, IClientSessionHandle? session)
        => session != null ? col.UpdateManyAsync(session, filter, update) : col.UpdateManyAsync(filter, update);

    private static Task InsertOneAsync(IMongoCollection<BsonDocument> col, BsonDocument doc, IClientSessionHandle? session)
        => session != null ? col.InsertOneAsync(session, doc) : col.InsertOneAsync(doc);
}
