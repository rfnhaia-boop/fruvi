using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Fruvi.Api.Auth;

/// <summary>
/// Trava por conta contra senha adivinhada de varios IPs. Vale igual para e-mail existente e inexistente
/// (quem ataca nao descobre quais contas existem). Contas reais tambem gravam o contador no banco
/// (UserProfile.FailedLoginCount/LockedUntilUtc), entao a trava sobrevive a reinicio.
/// Este mapa em memoria cobre e-mails que nao existem.
/// </summary>
public sealed class LoginThrottle
{
    public const int FreeAttempts = 5;                 // a 5a falha ja trava
    private const int MaxEntries = 20_000;

    private sealed record Entry(int Failures, DateTime LockedUntilUtc, DateTime LastUtc);
    private readonly ConcurrentDictionary<string, Entry> _unknown = new();

    /// <summary>Quanto tempo de trava aplicar para esta contagem de falhas (0 = sem trava).</summary>
    public static TimeSpan LockFor(int failures) => failures switch
    {
        < FreeAttempts => TimeSpan.Zero,
        < 10 => TimeSpan.FromMinutes(5),
        < 15 => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromHours(1)
    };

    private static string Key(string email)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())));

    public TimeSpan? LockedFor(string email, DateTime nowUtc)
    {
        if (_unknown.TryGetValue(Key(email), out var e) && e.LockedUntilUtc > nowUtc) return e.LockedUntilUtc - nowUtc;
        return null;
    }

    public void RegisterUnknownFailure(string email, DateTime nowUtc)
    {
        if (_unknown.Count > MaxEntries) Prune(nowUtc);
        _unknown.AddOrUpdate(Key(email),
            _ => new Entry(1, DateTime.MinValue, nowUtc),
            (_, old) =>
            {
                // falhas antigas (> 1 h sem tentar) comecam do zero
                var n = nowUtc - old.LastUtc > TimeSpan.FromHours(1) ? 1 : old.Failures + 1;
                return new Entry(n, nowUtc + LockFor(n), nowUtc);
            });
    }

    private readonly ConcurrentDictionary<string, List<DateTime>> _resets = new();

    /// <summary>Anti e-mail-bomba: no maximo 3 pedidos de recuperacao por hora por e-mail.</summary>
    public bool AllowReset(string email, DateTime nowUtc)
    {
        if (_resets.Count > MaxEntries) _resets.Clear();
        var list = _resets.GetOrAdd(Key(email), _ => new List<DateTime>());
        lock (list)
        {
            list.RemoveAll(t => nowUtc - t > TimeSpan.FromHours(1));
            if (list.Count >= 3) return false;
            list.Add(nowUtc);
            return true;
        }
    }

    private void Prune(DateTime nowUtc)
    {
        foreach (var kv in _unknown)
            if (nowUtc - kv.Value.LastUtc > TimeSpan.FromHours(1)) _unknown.TryRemove(kv.Key, out _);
        if (_unknown.Count > MaxEntries) _unknown.Clear(); // ultimo recurso: nunca crescer sem limite
    }
}
