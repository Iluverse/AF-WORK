using System.IO;
using System.Text.Json;

namespace AFWork.Core;

public sealed class Account
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Label { get; set; }
    public string Email { get; set; }
    public DateTime LastUsed { get; set; } = DateTime.Now;
}

/// <summary>
/// Comptes France Student mémorisés. Aucun secret ici : chaque compte a son propre profil
/// WebView2 (cookies chiffrés par Windows). Le compte « default » réutilise le profil existant.
/// </summary>
public sealed class AccountStore
{
    static string FilePath => Path.Combine(AppPaths.Data, "accounts.json");
    public List<Account> All { get; private set; } = new();
    public string CurrentId { get; set; }

    sealed class Data
    {
        public List<Account> Accounts { get; set; } = new();
        public string Current { get; set; }
    }

    public static AccountStore Load()
    {
        var s = new AccountStore();
        try
        {
            if (File.Exists(FilePath))
            {
                var d = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath));
                s.All = d?.Accounts ?? new();
                s.CurrentId = d?.Current;
            }
        }
        catch { }
        if (s.All.Count == 0) s.All.Add(new Account { Id = "default" });
        if (s.Current == null) s.CurrentId = s.All.OrderByDescending(a => a.LastUsed).First().Id;
        return s;
    }

    public Account Current => All.FirstOrDefault(a => a.Id == CurrentId);

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Data { Accounts = All, Current = CurrentId }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public Account Add()
    {
        var a = new Account();
        All.Add(a);
        Save();
        return a;
    }

    public void Remove(Account a)
    {
        All.Remove(a);
        if (All.Count == 0) All.Add(new Account { Id = "default" });
        if (CurrentId == a.Id) CurrentId = All[0].Id;
        Save();
    }

    public string Display(Account a) =>
        a == null ? "?" : !string.IsNullOrWhiteSpace(a.Label) ? a.Label : !string.IsNullOrWhiteSpace(a.Email) ? a.Email : "Compte sans nom";
}
