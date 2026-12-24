using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    // Textos que a equipe (ou um agente, ou uma importação) escreve e a loja mostra para todo mundo.
    private static readonly HashSet<Type> ShownInStore =
        [typeof(Product), typeof(Campaign), typeof(Coupon), typeof(DeliverySlot), typeof(DeliveryZone), typeof(CatalogCategory), typeof(ProductProfile), typeof(AppConfigSetting),
         typeof(DeliveryException), typeof(DeliveryCalendar)];

    // estes não são texto de tela: a ação da campanha tem lista fechada própria (CampaignEndpoints.SafeActionScript)
    private static readonly string[] NotText = ["ActionScript", "SecondaryImages"];

    // Textos do cliente e da operação que aparecem nas telas da equipe. Na gravação quem limpa é a API; aqui vale para o que já estava guardado.
    private static readonly Dictionary<Type, string[]> ShownInPanel = new()
    {
        [typeof(Order)] = ["CustomerName", "Address", "DeliveryPlace", "DeliveryWindow", "ReceivedBy", "ReceivedWhere", "RejectReason", "Issue", "Note"],
        [typeof(OrderLineItem)] = ["ProductName", "Label", "Note", "ChangedName", "ChangedLabel"],
        [typeof(OrderChange)] = ["Name", "Label", "FromName", "FromLabel", "Reason", "AnswerNote"],
        [typeof(OrderReview)] = ["TagsCsv", "Comment"],
        [typeof(UserProfile)] = ["Name", "Phone", "Avatar", "QuizEstilo", "QuizPonto", "QuizMomento"],
        [typeof(UserAddress)] = ["Label", "Street", "Complement", "Neighborhood", "DropOff"],
        [typeof(UserPaymentMethod)] = ["Label", "Subtitle"],
        [typeof(Conversation)] = ["CustomerName", "Address", "IssueTag"],
        [typeof(ChatMessage)] = ["Text"]
    };

    private static readonly ValueConverter<string, string> SafeText = new(v => v, v => Plain(v));
    private static readonly ValueConverter<string, string> SafeJson = new(v => v, v => PlainJson(v));

    /// <summary>
    /// Texto gravado antes da limpeza existir continua como foi escrito no banco (o histórico não é reescrito),
    /// mas sai do banco já sem os caracteres que virariam código. Vale para leitura inteira e para consulta de um campo só.
    /// </summary>
    private static void SafeReading(ModelBuilder model)
    {
        foreach (var entity in model.Model.GetEntityTypes())
        {
            var all = ShownInStore.Contains(entity.ClrType);
            if (!all && !ShownInPanel.ContainsKey(entity.ClrType)) continue;
            foreach (var p in entity.GetProperties().Where(p => p.ClrType == typeof(string) && !p.IsKey() && !p.IsForeignKey()))
            {
                if (all ? NotText.Contains(p.Name) : !ShownInPanel[entity.ClrType].Contains(p.Name)) continue;
                p.SetValueConverter(p.Name.EndsWith("Json", StringComparison.Ordinal) ? SafeJson : SafeText);
            }
        }
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Troca os caracteres que virariam código na página. A mesma regra que já valia para o texto do cliente.</summary>
    private void PlainText()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) || !ShownInStore.Contains(entry.Metadata.ClrType)) continue;
            foreach (var p in entry.Properties)
            {
                if (p.CurrentValue is not string text || text.Length == 0 || p.Metadata.IsKey() || NotText.Contains(p.Metadata.Name)) continue;
                if (entry.State == EntityState.Modified && !p.IsModified) continue;
                var safe = p.Metadata.Name.EndsWith("Json", StringComparison.Ordinal) ? PlainJson(text) : Plain(text);
                if (safe != text) p.CurrentValue = safe;
            }
        }
    }

    private static string Plain(string text) => text.AsSpan().IndexOfAny('<', '>', '"') < 0 ? text : text.Replace('<', '‹').Replace('>', '›').Replace('"', '”');

    // Dentro do JSON o "<" também pode vir escrito como \u003C: só lendo o texto de verdade dá para ver.
    private static string PlainJson(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return Plain(json); }
        var changed = false;
        JsonNode? Clean(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    var copy = new JsonObject();
                    foreach (var (key, value) in o) { var name = Plain(key); changed |= name != key; copy[name] = Clean(value); }
                    return copy;
                case JsonArray a:
                    return new JsonArray([.. a.Select(Clean)]);
                case JsonValue v when v.TryGetValue<string>(out var s):
                    var safe = Plain(s); changed |= safe != s;
                    return JsonValue.Create(safe);
                default:
                    return node?.DeepClone();
            }
        }
        var clean = Clean(root);
        return changed && clean is not null ? clean.ToJsonString(Readable) : json;
    }
}
