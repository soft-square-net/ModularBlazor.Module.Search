namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>Module.Tournament did not answer as it should: nothing is removed from the index, and the work is retried.</summary>
public sealed class TournamentsUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A published tournament as its public page tells it, in one language: the name and the finished HTML fragments by name.</summary>
public sealed record PublishedTournament(int Id, string Name, string? Sport, DateOnly? StartsOn, DateOnly? EndsOn, int Stamp,
    IReadOnlyDictionary<string, string>? Sections, IReadOnlyList<int>? Teams = null);

/// <summary>A player of a squad as the team's public page names them, in the page's language.</summary>
public sealed record PublishedSquadMember(string Name, int? ShirtNumber, string? Position);

/// <summary>A team's public page within a tournament, in one language: its name and its squad (names only).</summary>
public sealed record PublishedTeam(int TournamentId, int TeamId, string Name, IReadOnlyList<PublishedSquadMember>? Squad);

public sealed record PublishedTournamentList(int Total, IReadOnlyList<int> Ids);

/// <summary>Module.Tournament's anonymous public side, for the tenant of the current scope.</summary>
public interface IPublishedTournaments
{
    /// <summary>
    /// The tournament's public page in a language. Null when Tournament says there is no such published tournament.
    /// Throws <see cref="TournamentsUnavailableException"/> for anything else.
    /// </summary>
    Task<PublishedTournament?> GetAsync(int id, string language, CancellationToken ct);

    /// <summary>
    /// A team's public page within a published tournament, in a language. Null when Tournament says there is no such page (the team
    /// left, or the tournament was taken down). Throws <see cref="TournamentsUnavailableException"/> for anything else.
    /// </summary>
    Task<PublishedTeam?> GetTeamAsync(int tournamentId, int teamId, string language, CancellationToken ct);

    /// <summary>A page (from 1) of the published tournaments. A tenant without the module has none (empty list).</summary>
    Task<PublishedTournamentList> ListAsync(int page, int pageSize, CancellationToken ct);
}
