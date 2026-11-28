using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FrenRider.Models;
using FrenRider.Services;
using System.Text.Json;

namespace FrenRider.Tests;

public sealed class ConfigManagerActiveCharacterTests
{
    private const string ActiveCharacterKey = "Active Character@Excalibur";
    private const string OtherCharacterKey = "Other Character@Excalibur";
    private const string DifferentAccountCharacterKey = "Different Account@Excalibur";

    [Fact]
    public void AutomaticTargetFilterRoundTripsAndUsesSavedCharacterDuringTemporaryProfile()
    {
        var global = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("{}")!;
        Assert.Equal(new AutomaticTargetFilterSettings(false, 30f, false, false), global.AutomaticTargetFilter);
        global.AutomaticTargetFilter = new(true, 28f, true, false);
        var reloadedGlobal = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(
            Newtonsoft.Json.JsonConvert.SerializeObject(global))!;
        Assert.Equal(global.AutomaticTargetFilter, reloadedGlobal.AutomaticTargetFilter);

        var directory = Directory.CreateTempSubdirectory("FrenRiderTests-");
        try
        {
            var account = CreateAccount();
            var legacyCharacter = JsonSerializer.Deserialize<CharacterConfig>("""{"Enabled":true}""")!;
            Assert.Equal(AutomaticTargetFilterMode.Inherit, legacyCharacter.AutomaticTargetFilterMode);
            Assert.Equal(new AutomaticTargetFilterSettings(false, 30f, false, false), legacyCharacter.AutomaticTargetFilter);
            account.Characters[OtherCharacterKey] = legacyCharacter;
            var custom = new AutomaticTargetFilterSettings(true, 17.5f, false, true);
            account.Characters[ActiveCharacterKey].AutomaticTargetFilterMode = AutomaticTargetFilterMode.Custom;
            account.Characters[ActiveCharacterKey].AutomaticTargetFilter = custom;
            WriteAccount(directory.FullName, account);

            var pluginInterface = ActivationModeTests.Proxy<IDalamudPluginInterface>(
                (method, _) => method.Name == "GetPluginConfigDirectory" ? directory.FullName : null);
            var manager = new ConfigManager(pluginInterface, ActivationModeTests.Proxy<IPluginLog>((_, _) => null));
            manager.CurrentAccountId = account.AccountId;
            manager.EnsureCharacterExists("Active Character", "Excalibur");
            Assert.Equal(custom, manager.GetEffectiveAutomaticTargetFilter(reloadedGlobal.AutomaticTargetFilter));

            var overlay = new CharacterConfig { Enabled = true, AutomaticTargetFilterMode = AutomaticTargetFilterMode.Off };
            Assert.True(manager.TryInstallTemporaryProfile(new("owner", "island", "character", "proposal"), overlay));
            Assert.Same(overlay, manager.GetActiveConfig());
            Assert.Equal(custom, manager.GetEffectiveAutomaticTargetFilter(reloadedGlobal.AutomaticTargetFilter));

            manager.EnsureCharacterExists("Other Character", "Excalibur");
            Assert.Equal(reloadedGlobal.AutomaticTargetFilter,
                manager.GetEffectiveAutomaticTargetFilter(reloadedGlobal.AutomaticTargetFilter));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void LauncherAccountSelectionGroupsCharactersSeparatesAccountsAndPreservesLegacyProfile()
    {
        var launcherRoot = Path.Combine(Path.GetTempPath(), "FrenRiderTests", Path.GetRandomFileName());
        var configDirectory = Path.Combine(launcherRoot, "pluginConfigs", "FrenRider");
        Directory.CreateDirectory(configDirectory);

        try
        {
            const string legacyAccountId = "legacy-content-id";
            const string firstLauncherAccountId = "raw-launcher-account-a";
            const string secondLauncherAccountId = "raw-launcher-account-b";
            var legacyAccount = new AccountConfig
            {
                AccountId = legacyAccountId,
                AccountAlias = "Legacy W/X/V Account",
                DefaultConfig = new CharacterConfig
                {
                    FrenName = "Legacy Default@Excalibur",
                    Cling = 4.5f,
                },
                Characters = new Dictionary<string, CharacterConfig>
                {
                    [ActiveCharacterKey] = new()
                    {
                        FrenName = "Preserved Fren@Excalibur",
                        Cling = 7.25f,
                        Enabled = true,
                    },
                },
            };
            WriteAccount(configDirectory, legacyAccount);
            WriteLauncherConfig(launcherRoot, firstLauncherAccountId);

            var accounts = new Dictionary<string, AccountConfig>
            {
                [legacyAccountId] = legacyAccount,
            };
            var persistenceOrder = new List<string>();
            Assert.True(ConfigManager.TryReadLauncherAccountId(configDirectory, out var selectedAccountId, out var readError), readError);
            Assert.Equal(firstLauncherAccountId, selectedAccountId);

            Assert.True(ConfigManager.TrySelectLauncherAccount(
                accounts,
                selectedAccountId,
                ActiveCharacterKey,
                "Account A",
                SaveAccount,
                DeleteReplacedLegacyAccount,
                out var selectedAccount,
                out var selectionFailure), selectionFailure);

            var firstAccount = Assert.IsType<AccountConfig>(selectedAccount);
            Assert.Equal(firstLauncherAccountId, firstAccount.AccountId);
            Assert.Equal("Legacy W/X/V Account", firstAccount.AccountAlias);
            Assert.Equal("Legacy Default@Excalibur", firstAccount.DefaultConfig.FrenName);
            Assert.Equal(4.5f, firstAccount.DefaultConfig.Cling);
            Assert.Equal("Preserved Fren@Excalibur", firstAccount.Characters[ActiveCharacterKey].FrenName);
            Assert.Equal(7.25f, firstAccount.Characters[ActiveCharacterKey].Cling);
            Assert.True(firstAccount.Characters[ActiveCharacterKey].Enabled);
            Assert.True(File.Exists(Path.Combine(configDirectory, $"{firstLauncherAccountId}_FrenRider.json")));
            Assert.False(File.Exists(Path.Combine(configDirectory, $"{legacyAccountId}_FrenRider.json")));
            Assert.True(
                persistenceOrder.IndexOf($"save:{firstLauncherAccountId}")
                < persistenceOrder.IndexOf($"delete:{legacyAccountId}"));

            Assert.True(ConfigManager.TrySelectLauncherAccount(
                accounts,
                firstLauncherAccountId,
                OtherCharacterKey,
                "Account A",
                SaveAccount,
                DeleteReplacedLegacyAccount,
                out selectedAccount,
                out selectionFailure), selectionFailure);
            Assert.True(ConfigManager.TryEnsureCharacterExists(selectedAccount, OtherCharacterKey, out var addedCharacter));
            Assert.True(addedCharacter);
            Assert.True(SaveAccount(firstLauncherAccountId));

            Assert.Same(firstAccount, selectedAccount);
            Assert.Equal(2, firstAccount.Characters.Count);
            Assert.Contains(ActiveCharacterKey, firstAccount.Characters.Keys);
            Assert.Contains(OtherCharacterKey, firstAccount.Characters.Keys);

            WriteLauncherConfig(launcherRoot, secondLauncherAccountId);
            Assert.True(ConfigManager.TryReadLauncherAccountId(configDirectory, out selectedAccountId, out readError), readError);
            Assert.Equal(secondLauncherAccountId, selectedAccountId);
            Assert.True(ConfigManager.TrySelectLauncherAccount(
                accounts,
                selectedAccountId,
                DifferentAccountCharacterKey,
                "Account B",
                SaveAccount,
                DeleteReplacedLegacyAccount,
                out selectedAccount,
                out selectionFailure), selectionFailure);
            Assert.True(ConfigManager.TryEnsureCharacterExists(selectedAccount, DifferentAccountCharacterKey, out addedCharacter));
            Assert.True(addedCharacter);
            Assert.True(SaveAccount(secondLauncherAccountId));

            var secondAccount = Assert.IsType<AccountConfig>(selectedAccount);
            Assert.NotSame(firstAccount, secondAccount);
            Assert.Equal(secondLauncherAccountId, secondAccount.AccountId);
            Assert.Single(secondAccount.Characters);
            Assert.Contains(DifferentAccountCharacterKey, secondAccount.Characters.Keys);
            Assert.DoesNotContain(ActiveCharacterKey, secondAccount.Characters.Keys);
            Assert.True(File.Exists(Path.Combine(configDirectory, $"{secondLauncherAccountId}_FrenRider.json")));

            WriteLauncherConfig(launcherRoot, firstLauncherAccountId);
            var reloadedAccounts = Directory
                .GetFiles(configDirectory, "*_FrenRider.json")
                .Select(file => JsonSerializer.Deserialize<AccountConfig>(File.ReadAllText(file))!)
                .ToDictionary(account => account.AccountId);
            Assert.True(ConfigManager.TryReadLauncherAccountId(configDirectory, out selectedAccountId, out readError), readError);
            Assert.True(ConfigManager.TrySelectLauncherAccount(
                reloadedAccounts,
                selectedAccountId,
                OtherCharacterKey,
                "Account A",
                accountId =>
                {
                    WriteAccount(configDirectory, reloadedAccounts[accountId]);
                    return true;
                },
                _ => { },
                out selectedAccount,
                out selectionFailure), selectionFailure);

            var reloadedFirstAccount = Assert.IsType<AccountConfig>(selectedAccount);
            Assert.Equal(firstLauncherAccountId, reloadedFirstAccount.AccountId);
            Assert.Equal(2, reloadedFirstAccount.Characters.Count);
            Assert.Equal("Preserved Fren@Excalibur", reloadedFirstAccount.Characters[ActiveCharacterKey].FrenName);

            bool SaveAccount(string accountId)
            {
                persistenceOrder.Add($"save:{accountId}");
                if (!accounts.TryGetValue(accountId, out var account))
                    return false;

                WriteAccount(configDirectory, account);
                return true;
            }

            void DeleteReplacedLegacyAccount(string accountId)
            {
                persistenceOrder.Add($"delete:{accountId}");
                var file = Path.Combine(configDirectory, $"{accountId}_FrenRider.json");
                if (File.Exists(file))
                    File.Delete(file);
            }
        }
        finally
        {
            Directory.Delete(launcherRoot, recursive: true);
        }
    }

    [Fact]
    public void ExistingLauncherAccountCreatesNewGroupedCharacterFromAccountDefault()
    {
        const string launcherAccountId = "raw-launcher-account";
        const string legacyAccountId = "stale-legacy-account";
        var existingAccount = CreateAccount(launcherAccountId);
        existingAccount.AccountAlias = "Grouped Account";
        existingAccount.DefaultConfig.FrenName = "Grouped Default@Excalibur";
        existingAccount.DefaultConfig.Cling = 4.25f;
        existingAccount.Characters.Remove(OtherCharacterKey);

        var existingCharacter = existingAccount.Characters[ActiveCharacterKey];
        var existingCharacterBefore = JsonSerializer.Serialize(existingCharacter);
        var staleLegacyCharacter = new CharacterConfig
        {
            FrenName = "Stale Legacy@Excalibur",
            Cling = 9.75f,
            Enabled = false,
        };
        var legacyAccount = new AccountConfig
        {
            AccountId = legacyAccountId,
            Characters = new Dictionary<string, CharacterConfig>
            {
                [OtherCharacterKey] = staleLegacyCharacter,
            },
        };
        var staleLegacyBefore = JsonSerializer.Serialize(staleLegacyCharacter);
        var accounts = new Dictionary<string, AccountConfig>
        {
            [launcherAccountId] = existingAccount,
            [legacyAccountId] = legacyAccount,
        };
        var savedAccountIds = new List<string>();
        var deletedAccountIds = new List<string>();

        Assert.True(ConfigManager.TrySelectLauncherAccount(
            accounts,
            launcherAccountId,
            OtherCharacterKey,
            "Grouped Account",
            accountId =>
            {
                savedAccountIds.Add(accountId);
                return true;
            },
            deletedAccountIds.Add,
            out var selectedAccount,
            out var failure), failure);

        Assert.Same(existingAccount, selectedAccount);
        var groupedCharacter = existingAccount.Characters[OtherCharacterKey];
        Assert.Equivalent(existingAccount.DefaultConfig, groupedCharacter, strict: true);
        Assert.NotSame(existingAccount.DefaultConfig, groupedCharacter);
        Assert.NotEqual(staleLegacyCharacter.FrenName, groupedCharacter.FrenName);
        Assert.NotEqual(staleLegacyCharacter.Cling, groupedCharacter.Cling);
        Assert.Same(existingCharacter, existingAccount.Characters[ActiveCharacterKey]);
        Assert.Equal(existingCharacterBefore, JsonSerializer.Serialize(existingCharacter));
        Assert.Same(staleLegacyCharacter, legacyAccount.Characters[OtherCharacterKey]);
        Assert.Equal(staleLegacyBefore, JsonSerializer.Serialize(staleLegacyCharacter));
        Assert.Same(legacyAccount, accounts[legacyAccountId]);
        Assert.Equal(new[] { launcherAccountId }, savedAccountIds);
        Assert.Empty(deletedAccountIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoreLauncherIniAccountIdTakesPriorityOverWindowsConfig(bool pluginConfigsInsideCoreRoot)
    {
        var launcherRoot = Path.Combine(Path.GetTempPath(), "FrenRiderTests", Path.GetRandomFileName());
        var coreRoot = Path.Combine(launcherRoot, ".xlcore");
        var resolvedLauncherRoot = pluginConfigsInsideCoreRoot ? coreRoot : launcherRoot;
        var configDirectory = Path.Combine(resolvedLauncherRoot, "pluginConfigs", "FrenRider");
        Directory.CreateDirectory(configDirectory);
        Directory.CreateDirectory(coreRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(coreRoot, "launcher.ini"),
                "[Launcher]\nCurrentAccountId = \"core-account-id\"\n");
            WriteLauncherConfig(resolvedLauncherRoot, "windows-account-id");

            Assert.True(
                ConfigManager.TryReadLauncherAccountId(configDirectory, out var accountId, out var readError),
                readError);
            Assert.Equal("core-account-id", accountId);
        }
        finally
        {
            Directory.Delete(launcherRoot, recursive: true);
        }
    }

    [Fact]
    public void CollectorSelectionCreatesAndReusesOnePersistentAccount()
    {
        var accounts = new Dictionary<string, AccountConfig>();
        var savedAccountIds = new List<string>();

        Assert.True(ConfigManager.TrySelectCollectorAccount(
            accounts,
            ActiveCharacterKey,
            SaveAccount,
            out var selectedAccount,
            out var failure), failure);

        var collector = Assert.IsType<AccountConfig>(selectedAccount);
        Assert.StartsWith("collector-", collector.AccountId, StringComparison.OrdinalIgnoreCase);
        Assert.True(Guid.TryParseExact(collector.AccountId["collector-".Length..], "N", out _));
        Assert.Equal("Collector Account", collector.AccountAlias);
        Assert.Contains(ActiveCharacterKey, collector.Characters.Keys);
        Assert.Equal(new[] { collector.AccountId }, savedAccountIds);

        collector.Characters[ActiveCharacterKey].FrenName = "Persistent Fren@Excalibur";
        Assert.True(ConfigManager.TrySelectCollectorAccount(
            accounts,
            OtherCharacterKey,
            SaveAccount,
            out selectedAccount,
            out failure), failure);

        Assert.Same(collector, selectedAccount);
        Assert.Single(accounts);
        Assert.Equal("Persistent Fren@Excalibur", collector.Characters[ActiveCharacterKey].FrenName);
        Assert.Contains(OtherCharacterKey, collector.Characters.Keys);
        Assert.Equal(new[] { collector.AccountId, collector.AccountId }, savedAccountIds);

        bool SaveAccount(string accountId)
        {
            savedAccountIds.Add(accountId);
            return accounts.ContainsKey(accountId);
        }
    }

    [Fact]
    public void CollectorSelectionPrefersCharacterMatchThenAccountIdOrder()
    {
        var firstCollector = CreateAccount("collector-a");
        firstCollector.Characters.Clear();
        var matchingCollector = CreateAccount("collector-b");
        matchingCollector.Characters.Remove(ActiveCharacterKey);
        var accounts = new Dictionary<string, AccountConfig>
        {
            [matchingCollector.AccountId] = matchingCollector,
            [firstCollector.AccountId] = firstCollector,
        };
        var savedAccountIds = new List<string>();

        Assert.True(ConfigManager.TrySelectCollectorAccount(
            accounts,
            OtherCharacterKey,
            SaveAccount,
            out var selectedAccount,
            out var failure), failure);
        Assert.Same(matchingCollector, selectedAccount);
        Assert.Empty(savedAccountIds);

        Assert.True(ConfigManager.TrySelectCollectorAccount(
            accounts,
            ActiveCharacterKey,
            SaveAccount,
            out selectedAccount,
            out failure), failure);
        Assert.Same(firstCollector, selectedAccount);
        Assert.Equal(new[] { firstCollector.AccountId }, savedAccountIds);

        bool SaveAccount(string accountId)
        {
            savedAccountIds.Add(accountId);
            return true;
        }
    }

    [Fact]
    public void CollectorAccountIsExcludedFromLegacyReplacementAndProfileCopy()
    {
        var collector = CreateAccount("collector-existing");
        collector.AccountAlias = "Collector Account";
        collector.DefaultConfig.FrenName = "Collector Default@Excalibur";
        collector.Characters[ActiveCharacterKey].FrenName = "Collector Fren@Excalibur";
        var accounts = new Dictionary<string, AccountConfig>
        {
            [collector.AccountId] = collector,
        };
        var savedAccountIds = new List<string>();
        var deletedAccountIds = new List<string>();

        Assert.True(ConfigManager.TrySelectLauncherAccount(
            accounts,
            "real-launcher-account",
            ActiveCharacterKey,
            "Real Account",
            SaveAccount,
            deletedAccountIds.Add,
            out var selectedAccount,
            out var failure), failure);

        var realAccount = Assert.IsType<AccountConfig>(selectedAccount);
        Assert.NotSame(collector, realAccount);
        Assert.Equal("real-launcher-account", realAccount.AccountId);
        Assert.Empty(realAccount.Characters);
        Assert.Same(collector, accounts[collector.AccountId]);
        Assert.Equal("Collector Fren@Excalibur", collector.Characters[ActiveCharacterKey].FrenName);
        Assert.Equal(new[] { realAccount.AccountId }, savedAccountIds);
        Assert.Empty(deletedAccountIds);

        bool SaveAccount(string accountId)
        {
            savedAccountIds.Add(accountId);
            return accounts.ContainsKey(accountId);
        }
    }

    [Fact]
    public void ActiveLookupReturnsOnlyExactProfileFromCurrentAccount()
    {
        var account = CreateAccount();

        var resolved = ConfigManager.ResolveActiveConfigOrDisabled(
            account,
            account.AccountId,
            ActiveCharacterKey);

        Assert.Same(account.Characters[ActiveCharacterKey], resolved);
        Assert.NotSame(account.DefaultConfig, resolved);
        Assert.NotSame(account.Characters[OtherCharacterKey], resolved);
        Assert.Equal("Active Fren@Excalibur", resolved.FrenName);
    }

    [Theory]
    [InlineData(null, ActiveCharacterKey)]
    [InlineData("", ActiveCharacterKey)]
    [InlineData("different-account", ActiveCharacterKey)]
    [InlineData("account", null)]
    [InlineData("account", "")]
    [InlineData("account", "Missing Character@Excalibur")]
    public void MissingOrMismatchedActiveStateReturnsFreshDisabledConfig(
        string? currentAccountId,
        string? activeCharacterKey)
    {
        var account = CreateAccount();

        var first = ConfigManager.ResolveActiveConfigOrDisabled(account, currentAccountId, activeCharacterKey);
        first.Enabled = true;
        var second = ConfigManager.ResolveActiveConfigOrDisabled(account, currentAccountId, activeCharacterKey);

        Assert.False(second.Enabled);
        Assert.False(second.AutoSyncFate);
        Assert.False(second.AdsEnableChestOpening);
        Assert.False(second.TeleportOfferAutoAccept);
        Assert.False(second.PartyInviteAutoAccept);
        Assert.False(second.ExitAfterDutyEnds);
        Assert.NotSame(first, second);
        Assert.NotSame(account.DefaultConfig, second);
        Assert.NotSame(account.Characters[ActiveCharacterKey], second);
        Assert.NotSame(account.Characters[OtherCharacterKey], second);
    }

    [Fact]
    public void CharacterMissingFromCurrentAccountDoesNotResolveFromAnotherAccount()
    {
        var selectedAccount = CreateAccount();
        selectedAccount.Characters.Remove(ActiveCharacterKey);
        var otherAccount = CreateAccount("other-account");
        otherAccount.Characters[ActiveCharacterKey].FrenName = "Wrong Account Fren@Excalibur";

        var resolved = ConfigManager.ResolveActiveConfigOrDisabled(
            selectedAccount,
            selectedAccount.AccountId,
            ActiveCharacterKey);

        Assert.False(resolved.Enabled);
        Assert.NotSame(selectedAccount.DefaultConfig, resolved);
        Assert.NotSame(otherAccount.Characters[ActiveCharacterKey], resolved);
        Assert.NotEqual("Wrong Account Fren@Excalibur", resolved.FrenName);
    }

    [Fact]
    public void EditingDefaultOrOtherProfileCannotChangeActiveProfile()
    {
        var account = CreateAccount();
        var active = ConfigManager.ResolveActiveConfigOrDisabled(account, account.AccountId, ActiveCharacterKey);
        var defaultEditing = ConfigManager.ResolveEditingConfigOrDisabled(account, "");
        var otherEditing = ConfigManager.ResolveEditingConfigOrDisabled(account, OtherCharacterKey);

        defaultEditing.FrenName = "Edited Default@Excalibur";
        defaultEditing.Enabled = true;
        otherEditing.FrenName = "Edited Other@Excalibur";
        otherEditing.Enabled = false;

        Assert.Same(account.DefaultConfig, defaultEditing);
        Assert.Same(account.Characters[OtherCharacterKey], otherEditing);
        Assert.Same(account.Characters[ActiveCharacterKey], active);
        Assert.Equal("Active Fren@Excalibur", active.FrenName);
        Assert.True(active.Enabled);
    }

    [Fact]
    public void CharacterCreationUsesOnlyLauncherSelectedAccount()
    {
        var selectedAccount = CreateAccount();
        selectedAccount.Characters.Remove(ActiveCharacterKey);
        selectedAccount.DefaultConfig.FrenName = "Selected Default@Excalibur";
        var otherAccount = CreateAccount("other-account");
        otherAccount.Characters[ActiveCharacterKey].FrenName = "Other Account Existing@Excalibur";

        var succeeded = ConfigManager.TryEnsureCharacterExists(
            selectedAccount,
            ActiveCharacterKey,
            out var added);

        Assert.True(succeeded);
        Assert.True(added);
        Assert.Equal("Selected Default@Excalibur", selectedAccount.Characters[ActiveCharacterKey].FrenName);
        Assert.NotSame(selectedAccount.DefaultConfig, selectedAccount.Characters[ActiveCharacterKey]);
        Assert.Equal("Other Account Existing@Excalibur", otherAccount.Characters[ActiveCharacterKey].FrenName);
    }

    [Fact]
    public void ActiveProfileCannotBeDeletedWhileOtherProfileCan()
    {
        var account = CreateAccount();

        var deletedActive = ConfigManager.TryDeleteCharacter(account, ActiveCharacterKey, ActiveCharacterKey);
        var deletedOther = ConfigManager.TryDeleteCharacter(account, ActiveCharacterKey, OtherCharacterKey);

        Assert.False(deletedActive);
        Assert.True(deletedOther);
        Assert.True(account.Characters.ContainsKey(ActiveCharacterKey));
        Assert.False(account.Characters.ContainsKey(OtherCharacterKey));
    }

    private static AccountConfig CreateAccount(string accountId = "account")
        => new()
        {
            AccountId = accountId,
            DefaultConfig = new CharacterConfig
            {
                FrenName = "Default Fren@Excalibur",
                Enabled = true,
            },
            Characters = new Dictionary<string, CharacterConfig>
            {
                [ActiveCharacterKey] = new()
                {
                    FrenName = "Active Fren@Excalibur",
                    Enabled = true,
                },
                [OtherCharacterKey] = new()
                {
                    FrenName = "Other Fren@Excalibur",
                    Enabled = true,
                },
            },
        };

    private static void WriteLauncherConfig(string launcherRoot, string accountId)
        => File.WriteAllText(
            Path.Combine(launcherRoot, "launcherConfigV3.json"),
            JsonSerializer.Serialize(new { CurrentAccountId = accountId }));

    private static void WriteAccount(string configDirectory, AccountConfig account)
        => File.WriteAllText(
            Path.Combine(configDirectory, $"{account.AccountId}_FrenRider.json"),
            JsonSerializer.Serialize(account));
}
