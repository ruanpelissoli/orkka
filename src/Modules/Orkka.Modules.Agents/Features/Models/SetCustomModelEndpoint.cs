namespace Orkka.Modules.Agents.Features.Models;

using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Orkka.Modules.Agents.Contracts;
using Orkka.Modules.Agents.Domain;
using Orkka.Modules.Agents.Infrastructure;
using Orkka.SharedKernel.Caching;
using Orkka.SharedKernel.Security;

public sealed record SetCustomModelRequest(string Provider, string ModelId, bool? Enabled);
public sealed record SetCustomModelResponse(string Id, bool Changed);

/// <summary>Manages this installation's manual chat models. The input is the CLI id,
/// including any vendor segment required by the CLI. Only Orkka adds routing prefixes.</summary>
public sealed class SetCustomModelEndpoint(
    AgentsDbContext db, ICurrentUser currentUser, ICacheInvalidator cache)
    : Endpoint<SetCustomModelRequest, SetCustomModelResponse>
{
    public override void Configure() => Put("/api/models/custom");

    public override async Task HandleAsync(SetCustomModelRequest req, CancellationToken ct)
    {
        if (!await PermissionGuard.AuthorizeAsync(currentUser, this, Permission.AgentsConfigure))
            return;

        if (!Enum.TryParse<AiProvider>(req.Provider, out var provider)
            || !Enum.IsDefined(provider) || provider == AiProvider.PixelLab
            || provider.ToString() != req.Provider || req.Enabled is not bool enabled)
        {
            ThrowError("Choose a supported chat provider and specify whether to enable the model.");
            return;
        }

        var raw = req.ModelId?.Trim();
        // The id becomes a single CLI argument. Reject flags, paths, whitespace and shell syntax.
        if (string.IsNullOrEmpty(raw) || raw.Length > 100 || !char.IsAsciiLetterOrDigit(raw[0])
            || raw.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-:/@+".Contains(c))
            || raw.Contains("..") || raw.Contains("//") || raw.EndsWith('/')
            || (provider == AiProvider.OpenCode && !raw.Contains('/')))
        {
            ThrowError("Enter the exact model ID without spaces or flags. OpenCode needs provider/model.");
            return;
        }

        var id = ModelProviders.CatalogId(provider, raw);
        if (id.Length > 100)
        {
            ThrowError($"The model ID for this provider must be at most {100 - (id.Length - raw.Length)} characters.");
            return;
        }

        // Catalog lookups ignore case. Serialize the lookup and insert on SQLite so concurrent
        // requests with different casing cannot create two rows for the same model.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await db.AiModels.SingleOrDefaultAsync(
            m => EF.Functions.Collate(m.ModelId, "NOCASE") == id, ct);

        if (row is null)
        {
            if (!enabled)
            {
                await Send.NotFoundAsync(ct);
                return;
            }

            row = new AiModel
            {
                Id = Ulid.NewUlid(),
                ModelId = id,
                DisplayName = raw,
                Provider = provider,
                Kind = AiModelKind.Chat,
                Description = raw,
                SupportsMcp = provider == AiProvider.Anthropic,
                RequiresRunner = ModelCatalogSeed.ProviderRequiresRunner(provider),
                Origin = AiModelOrigin.Admin,
                SortOrder = (await db.AiModels.MaxAsync(m => (int?)m.SortOrder, ct) ?? 0) + 10,
            };
            db.AiModels.Add(row);
        }
        else if (row.IsEnabled == enabled && row.Kind == AiModelKind.Chat && row.Provider == provider)
        {
            await Send.OkAsync(new SetCustomModelResponse(row.ModelId, false), ct);
            return;
        }
        else if (row.IsBuiltIn || row.Origin != AiModelOrigin.Admin
            || row.Provider != provider || row.Kind != AiModelKind.Chat)
        {
            ThrowError("This ID belongs to the built-in catalog. Only manually added models can be changed.");
            return;
        }
        else
        {
            // Keep existing assignments resolvable when a user removes a model from the picker.
            row.IsEnabled = enabled;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await cache.RemoveAsync(CacheKeys.ModelCatalog, CancellationToken.None);
        await Send.OkAsync(new SetCustomModelResponse(row.ModelId, true), ct);
    }
}
