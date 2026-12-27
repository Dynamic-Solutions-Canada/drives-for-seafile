using System.IO;
using System.Security.Cryptography;
using DrivesForSeafile.Classes;
using WinUIAppKit.Settings;

namespace DrivesForSeafile.Services;

/// <summary>
/// Keeps the accounts between runs, encrypted to the Windows user (SEC-1). They are apart from the settings on purpose:
/// resetting the settings, or finding their file damaged, must not leave drives behind that no account belongs to.
/// </summary>
public sealed class AccountStore
{
    private const string FileName = "accounts";

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    // The folder, the pattern and the entropy are permanent once released: changing one loses every saved account.
    private readonly ProtectedStore _store = new(
        SettingsManager.DataDirectory,
        "protected-{0}.dat",
        "DrivesForSeafile.ProtectedStore.v1"u8.ToArray(),
        logError: (what, e) => Logger.Error(e, "Accounts: {What}", what));

    private readonly SavedAccounts _saved;

    public AccountStore()
    {
        SavedAccounts? saved = _store.Load<SavedAccounts>(FileName);
        IsUnreadable = saved is null && _store.Exists(FileName);
        _saved = saved ?? new SavedAccounts();

        if (_saved.DeviceId.Length == 0)
        {
            _saved.DeviceId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
        }
    }

    /// <summary>
    /// True when there is a file that could not be read, so accounts may be missing. The file is replaced only when the
    /// person adds an account, because it may well be readable the next time the app starts.
    /// </summary>
    public bool IsUnreadable { get; private set; }

    public string DeviceId => _saved.DeviceId;

    public IReadOnlyList<SavedAccount> Accounts => _saved.Accounts;

    /// <inheritdoc cref="SavedAccounts.DrivesPlace"/>
    public string DrivesPlace
    {
        get => _saved.DrivesPlace ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        set
        {
            _saved.DrivesPlace = value;
            Save();
        }
    }

    public void Add(SavedAccount account)
    {
        _saved.Accounts.Add(account);
        Save();
    }

    public void Remove(SavedAccount account)
    {
        _saved.Accounts.Remove(account);
        Save();
    }

    /// <summary>
    /// Saves changes made to the accounts themselves. A file that could not be read stays as it is until there is an
    /// account to save, and a copy of it is kept then.
    /// </summary>
    public void Save()
    {
        if (IsUnreadable)
        {
            if (_saved.Accounts.Count == 0)
            {
                Logger.Warn("Not saved, because the accounts that could not be read would be lost");
                return;
            }

            KeepUnreadable();
            IsUnreadable = false;
        }

        _store.Save(FileName, _saved);
    }

    /// <summary>
    /// Whether an account is in the file. Saving only logs what goes wrong, and an account that is not in the file would
    /// be gone after a restart.
    /// </summary>
    public bool IsSaved(SavedAccount account) =>
        _store.Load<SavedAccounts>(FileName)?.Accounts.Any(saved => saved.Id == account.Id && saved.Token == account.Token) == true;

    private void KeepUnreadable()
    {
        string path = _store.PathFor(FileName);

        try
        {
            File.Copy(path, path + ".bad", overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Logger.Warn(e, "The accounts that could not be read could not be copied");
        }
    }
}
