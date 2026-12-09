using System.Globalization;
using System.Text;
using ETAM.Application.Interfaces;
using ETAM.Domain.Common;
using ETAM.Domain.Entities;
using ETAM.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ETAM.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Renseigne automatiquement CreatedAt/UpdatedAt/CreatedBy/UpdatedBy, convertit les
/// suppressions en soft-delete (IsDeleted) et écrit une entrée dans le journal d'audit
/// pour chaque Ajout / Modification / Suppression fait par un utilisateur connecté.
///
/// Le journal dit QUI a fait QUOI : pour une modification, il garde chaque champ changé
/// avec sa valeur avant et après (« Quantité : 11 → 12 »). Pour un ajout, les valeurs
/// saisies ; pour une suppression, ce qui a été supprimé.
/// </summary>
public class AuditableEntityInterceptor : SaveChangesInterceptor
{
    private readonly ICurrentUserService _currentUser;

    public AuditableEntityInterceptor(ICurrentUserService currentUser) => _currentUser = currentUser;

    /// <summary>Colonnes techniques : jamais affichées dans le journal.</summary>
    private static readonly HashSet<string> ChampsTechniques = new()
    {
        nameof(BaseEntity.Id), nameof(BaseEntity.CreatedAt), nameof(BaseEntity.CreatedBy),
        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy), nameof(BaseEntity.RowVersion),
        nameof(BaseEntity.IsDeleted)
    };

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ApplyAsync(eventData.Context, synchrone: true, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        await ApplyAsync(eventData.Context, synchrone: false, ct);
        return await base.SavingChangesAsync(eventData, result, ct);
    }

    private async Task ApplyAsync(DbContext? context, bool synchrone, CancellationToken ct)
    {
        if (context is null) return;
        var user = _currentUser.UserName ?? _currentUser.UserId ?? "système";
        var now = DateTime.UtcNow;

        // On n'audite que les actions d'un utilisateur réellement connecté
        // (pas le seed / les tâches système), pour garder le journal lisible.
        bool auditerActions = !string.IsNullOrEmpty(_currentUser.UserId) || !string.IsNullOrEmpty(_currentUser.UserName);

        var journaux = new List<AuditLog>();

        foreach (EntityEntry<BaseEntity> entry in context.ChangeTracker.Entries<BaseEntity>().ToList())
        {
            // Ne jamais auditer le journal lui-même (évite la récursion).
            if (entry.Entity is AuditLog) continue;

            TypeActionAudit? action = null;
            string? avant = null;
            string? apres = null;

            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.CreatedBy = user;
                    action = TypeActionAudit.Ajout;
                    if (auditerActions) apres = Valeurs(entry);
                    break;

                case EntityState.Modified:
                    if (entry.Entity.IsDeleted && !Equals(entry.Property(nameof(BaseEntity.IsDeleted)).OriginalValue, true))
                    {
                        action = TypeActionAudit.Suppression;
                        if (auditerActions) avant = Valeurs(entry);
                    }
                    else
                    {
                        var changements = auditerActions
                            ? await ChangementsAsync(entry, synchrone, ct)
                            : new List<(string, string, string)>();

                        // Un enregistrement « marqué modifié » mais dont aucune valeur n'a
                        // réellement bougé n'a rien à faire dans le journal : il le noierait.
                        if (auditerActions && changements.Count == 0)
                        {
                            entry.Entity.UpdatedAt = now;
                            entry.Entity.UpdatedBy = user;
                            break;
                        }

                        action = TypeActionAudit.Modification;
                        avant = string.Join(" ; ", changements.Select(c => $"{c.Item1} : {c.Item2}"));
                        apres = string.Join(" ; ", changements.Select(c => $"{c.Item1} : {c.Item3}"));
                    }
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = user;
                    break;

                case EntityState.Deleted:
                    // Soft delete : on n'efface jamais physiquement.
                    if (auditerActions) avant = Valeurs(entry);
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = user;
                    action = TypeActionAudit.Suppression;
                    break;
            }

            if (auditerActions && action is not null)
            {
                var description = DescriptionEntite(entry.Entity);
                journaux.Add(new AuditLog
                {
                    Action = action.Value,
                    Entite = LibelleEntite(entry.Entity.GetType().Name),
                    CleEntite = entry.Entity.Id != 0 ? entry.Entity.Id.ToString() : null,
                    AncienneValeur = Couper(avant),
                    NouvelleValeur = Couper(Prefixer(description, apres)),
                    UtilisateurId = _currentUser.UserId,
                    UtilisateurNom = user,
                    AdresseIp = _currentUser.IpAddress,
                    Navigateur = _currentUser.UserAgent,
                    DateAction = now,
                    CreatedAt = now,
                    CreatedBy = user
                });
            }
        }

        if (journaux.Count > 0)
            context.AddRange(journaux);
    }

    /// <summary>
    /// Champs réellement changés : (libellé, avant, après).
    ///
    /// Quand l'enregistrement a été rattaché sans avoir été lu (Update d'un objet
    /// reçu d'un formulaire), EF ne connaît pas les anciennes valeurs : on les relit
    /// en base, sinon le journal dirait « modifié » sans dire quoi.
    /// </summary>
    private static async Task<List<(string, string, string)>> ChangementsAsync(
        EntityEntry<BaseEntity> entry, bool synchrone, CancellationToken ct)
    {
        var proprietes = entry.Properties
            .Where(p => !ChampsTechniques.Contains(p.Metadata.Name) && Affichable(p.Metadata.ClrType))
            .ToList();

        var modifiees = proprietes.Where(p => p.IsModified).ToList();
        var resultat = modifiees
            .Where(p => !Equals(p.OriginalValue, p.CurrentValue))
            .Select(p => (Libelle(p.Metadata.Name), Formater(p.OriginalValue), Formater(p.CurrentValue)))
            .ToList();

        if (resultat.Count > 0 || modifiees.Count == 0) return resultat;

        var base_ = synchrone ? entry.GetDatabaseValues() : await entry.GetDatabaseValuesAsync(ct);
        if (base_ is null) return resultat;

        foreach (var p in modifiees)
        {
            var ancienne = base_[p.Metadata.Name];
            if (!Equals(ancienne, p.CurrentValue))
                resultat.Add((Libelle(p.Metadata.Name), Formater(ancienne), Formater(p.CurrentValue)));
        }
        return resultat;
    }

    /// <summary>Toutes les valeurs renseignées d'un enregistrement (ajout ou suppression).</summary>
    private static string Valeurs(EntityEntry<BaseEntity> entry)
    {
        var morceaux = entry.Properties
            .Where(p => !ChampsTechniques.Contains(p.Metadata.Name) && Affichable(p.Metadata.ClrType))
            .Select(p => (p.Metadata.Name, Valeur: entry.State == EntityState.Added ? p.CurrentValue : p.OriginalValue))
            .Where(x => x.Valeur is not null && !(x.Valeur is string s && string.IsNullOrWhiteSpace(s)))
            .Select(x => $"{Libelle(x.Name)} : {Formater(x.Valeur)}");
        return string.Join(" ; ", morceaux);
    }

    // Les fichiers joints (byte[]) et autres types complexes ne vont pas dans le journal.
    private static bool Affichable(Type t)
    {
        var u = Nullable.GetUnderlyingType(t) ?? t;
        return u.IsPrimitive || u.IsEnum || u == typeof(string) || u == typeof(decimal)
               || u == typeof(DateTime) || u == typeof(DateTimeOffset) || u == typeof(Guid);
    }

    private static string Formater(object? v) => v switch
    {
        null => "—",
        string s when string.IsNullOrWhiteSpace(s) => "—",
        string s => s.Length > 120 ? s[..120] + "…" : s,
        decimal d => d.ToString("#,0.###", CultureInfo.InvariantCulture),
        double d => d.ToString("#,0.###", CultureInfo.InvariantCulture),
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm"),
        bool b => b ? "oui" : "non",
        _ => v.ToString() ?? "—"
    };

    // « PrixUnitaireEstime » -> « Prix unitaire estime », avec quelques libellés métier.
    private static string Libelle(string nom) => nom switch
    {
        "Designation" => "Désignation",
        "Categorie" => "Catégorie / rubrique",
        "Unite" => "Unité",
        "Stocke" => "Géré en stock",
        "Quantite" => "Quantité",
        "PrixUnitaire" => "Prix unitaire",
        "PrixUnitaireEstime" => "Prix unitaire",
        "QuantiteRecue" => "Quantité reçue",
        "QuantiteUtilisee" => "Quantité utilisée",
        "QuantiteEntree" => "Entrée",
        "QuantiteSortie" => "Sortie",
        "SeuilMinimal" => "Seuil minimal",
        "Localite" => "Localité",
        "DatePrevision" => "Date",
        "DateMouvement" => "Date",
        "PrevisionGlobaleLigneId" => "Poste du plan",
        "MontantMarche" => "Montant du marché",
        "Benefice" => "Bénéfice",
        _ => Decouper(nom)
    };

    private static string Decouper(string nom)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < nom.Length; i++)
        {
            var c = nom[i];
            if (i > 0 && char.IsUpper(c)) sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string? Prefixer(string? description, string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return description;
        if (string.IsNullOrWhiteSpace(description)) return detail;
        return $"{description} — {detail}";
    }

    private static string? Couper(string? s) => s is null ? null : s.Length > 4000 ? s[..4000] + "…" : s;

    // Nom lisible de l'entité (ex : "MouvementMateriau" -> "Mouvement matériau").
    public static string LibelleEntite(string typeName) => typeName switch
    {
        "Materiau" => "Matériau",
        "MouvementMateriau" => "Mouvement matériau",
        "Chantier" => "Chantier",
        "Depense" => "Dépense",
        "PrevisionJournaliere" => "Prévision",
        "PrevisionLigne" => "Ligne de prévision",
        "PrevisionGlobale" => "Plan du projet",
        "PrevisionGlobaleLigne" => "Ligne du plan du projet",
        "PrevisionMensuelle" => "Enveloppe du mois",
        "RapportTravail" => "Rapport de travail",
        "Approvisionnement" => "Approvisionnement",
        "ApprovisionnementLigne" => "Ligne d'approvisionnement",
        "Decaissement" => "Sortie d'argent",
        "PieceJointe" => "Pièce jointe",
        "Fournisseur" => "Fournisseur",
        "DetteFournisseur" => "Dette fournisseur",
        "CompteBancaire" => "Compte bancaire",
        "MouvementBancaire" => "Mouvement bancaire",
        "BudgetCompte" => "Budget",
        "ArticleCatalogue" => "Article catalogue",
        "Parametre" => "Paramètre",
        _ => typeName
    };

    // Essaie d'extraire un libellé parlant (désignation, nom, référence...) pour le journal.
    private static string? DescriptionEntite(object e)
    {
        var type = e.GetType();
        foreach (var nom in new[] { "Designation", "Nom", "Libelle", "Reference", "Numero", "Titre", "Motif", "Cle" })
        {
            var prop = type.GetProperty(nom);
            if (prop?.GetValue(e) is string valeur && !string.IsNullOrWhiteSpace(valeur))
                return valeur.Length > 200 ? valeur[..200] : valeur;
        }
        return null;
    }
}
