using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Commands;
using CSSharpUtils.Extensions;
using hvhgg_essentials.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net.Http.Headers;
using System.Text.Json;

namespace hvhgg_essentials;

public class Plugin : BasePlugin, IPluginConfig<Cs2EssentialsConfig>
{
    public override string ModuleName => "Reztop-essentials";
    public override string ModuleVersion => "1.6.0";
    public override string ModuleAuthor => "RezTop";
    public override string ModuleDescription => "Основные функции для CS2 сервера RezTop";
    public Cs2EssentialsConfig Config { get; set; } = new();

    private static readonly HttpClient UpdateHttpClient = CreateUpdateHttpClient();

    private static HttpClient CreateUpdateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RezEssentials-UpdateChecker/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
    
    private ServiceProvider? _serviceProvider;
    private readonly List<string> _blockedPurchaseCommands = new();
    
    public required MemoryFunctionVoid<CCSPlayer_MovementServices, IntPtr> RunCommand;

    public void OnConfigParsed(Cs2EssentialsConfig config)
    {
        Config = config;
        config.Update();
        
        RapidFire.hvh_restrict_rapidfire.Value = (int) Config.RapidFireFixMethod;
        RapidFire.hvh_rapidfire_reflect_scale.Value = Config.RapidFireReflectScale;
        FriendlyFire.hvh_unmatched_friendlyfire.Value = Config.UnmatchedFriendlyFire;
        TeleportFix.hvh_restrict_teleport.Value = Config.RestrictTeleport;
        WeaponRestrict.hvh_restrict_awp.Value = Config.AllowedAwpCount;
        WeaponRestrict.hvh_restrict_scout.Value = Config.AllowedScoutCount;
        WeaponRestrict.hvh_restrict_auto.Value = Config.AllowedAutoSniperCount;
        WeaponRestrict.hvh_bypass_weapon_restrict_flag.Value = Config.WeaponRestrictBypassFlags;
        ResetScore.hvh_resetscore.Value = Config.AllowResetScore;
        RageQuit.hvh_ragequit.Value = Config.AllowRageQuit;
    }

    public override void Load(bool hotReload)
    {
        base.Load(hotReload);

        Console.WriteLine("[RezTop] Начинаю загрузку Reztop-essentials");

        var services = new ServiceCollection();
        
        services.AddLogging(options =>
        {
            options.AddConsole();
        });
        
        services.AddSingleton(this);
        services.AddSingleton<RageQuit>();
        services.AddSingleton<ResetScore>();
        services.AddSingleton<RapidFire>();
        services.AddSingleton<WeaponRestrict>();
        services.AddSingleton<FriendlyFire>();
        services.AddSingleton<TeleportFix>();
        services.AddSingleton<Misc>();
        
        _serviceProvider = services.BuildServiceProvider();
        
        // register features
        // Низкоуровневая блокировка исходящих svc_PeerList.
        if (Config.EnableBlockPeerList)
            BlockPeerListHook.Install(Logger);

        UseWeaponRestrict();
        UseWeaponPurchaseBlocker();
        UseRapidFireRestrict();
        UseFriendlyFireRestrict();
        UseRageQuit();
        UseResetScore();
        UseMisc();
        UseTeleport();
        
        Console.WriteLine("[RezTop] Загрузка Reztop-essentials завершена");

        // Проверка релиза выполняется в фоне и не задерживает загрузку плагина.
        _ = CheckForUpdatesAsync();
    }



    private void UseTeleport()
    {
        var teleportFix = _serviceProvider!.GetRequiredService<TeleportFix>();
        
        Console.WriteLine("[RezTop] Устанавливаю хук RunCommand");
        
        RunCommand = new MemoryFunctionVoid<CCSPlayer_MovementServices, IntPtr>(GameData.GetSignature("RunCommand"));
        RunCommand.Hook(teleportFix.RunCommand, HookMode.Pre);
    }
    private void UseMisc()
    {
        Console.WriteLine("[RezTop] Регистрирую дополнительные команды");
        
        var misc = _serviceProvider!.GetRequiredService<Misc>();
        RegisterConsoleCommandAttributeHandlers(misc);
        
        RegisterEventHandler<EventPlayerSpawn>((eventPlayerSpawn, _) =>
        {
            misc.AnnounceRules(eventPlayerSpawn.Userid);
            
            return HookResult.Continue;
        });
        
        Console.WriteLine("[RezTop] Регистрация дополнительных команд завершена");
    }
    private void UseResetScore()
    {
        Console.WriteLine("[RezTop] Регистрирую команду обнуления счёта");
        
        var resetScore = _serviceProvider!.GetRequiredService<ResetScore>();
        RegisterConsoleCommandAttributeHandlers(resetScore);
        
        Console.WriteLine("[RezTop] Регистрация команды обнуления счёта завершена");
    }
    private void UseRageQuit()
    {
        Console.WriteLine("[RezTop] Регистрирую команду выхода с сервера");
        
        var rageQuit = _serviceProvider!.GetRequiredService<RageQuit>();
        RegisterConsoleCommandAttributeHandlers(rageQuit);
        
        Console.WriteLine("[RezTop] Регистрация команды выхода с сервера");
    }
    private void UseFriendlyFireRestrict()
    {
        Console.WriteLine("[RezTop] Регистрирую обработчик дружественного огня");
        
        var friendlyFire = _serviceProvider!.GetRequiredService<FriendlyFire>();
        RegisterListener<Listeners.OnEntityTakeDamagePre>(friendlyFire.OnTakeDamagePre);
        
        Console.WriteLine("[RezTop] Обработчик дружественного огня зарегистрирован");
    }
    private void UseRapidFireRestrict()
    {
        Console.WriteLine("[RezTop] Регистрирую обработчики Rapid Fire");
        
        var rapidFire = _serviceProvider!.GetRequiredService<RapidFire>();
        RegisterEventHandler<EventBulletImpact>(rapidFire.OnBulletImpact, HookMode.Pre);
        RegisterEventHandler<EventWeaponFire>(rapidFire.OnWeaponFire);
        RegisterListener<Listeners.OnEntityTakeDamagePre>(rapidFire.OnTakeDamagePre);
        // Legacy hook is retained only for Reflect modes, because the new listener cannot redirect the damage target.
#pragma warning disable CS0618
        VirtualFunctions.CBaseEntity_TakeDamageOldFunc.Hook(rapidFire.OnTakeDamage, HookMode.Pre);
#pragma warning restore CS0618
        
        Console.WriteLine("[RezTop] Обработчики Rapid Fire зарегистрированы");
    }
    private void UseWeaponRestrict()
    {
        Console.WriteLine("[RezTop] Регистрирую обработчики ограничения оружия");
        
        var weaponRestrict = _serviceProvider!.GetRequiredService<WeaponRestrict>();
        VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(weaponRestrict.OnWeaponCanAcquire, HookMode.Pre);
        
        Console.WriteLine("[RezTop] Обработчики ограничения оружия зарегистрированы");
    }

    private HookResult BlockWeaponPurchaseCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        return HookResult.Handled;
    }

    private void UseWeaponPurchaseBlocker()
    {
        // Команды стандартной закупки, меню покупки, автозакупки и патронов.
        string[] commands =
        {
            "buy",
            "buymenu",
            "autobuy",
            "rebuy",
            "buyammo1",
            "buyammo2"
        };

        foreach (var command in commands)
        {
            AddCommandListener(command, BlockWeaponPurchaseCommand, HookMode.Pre);
            _blockedPurchaseCommands.Add(command);
        }

        Console.WriteLine("[RezTop] Штатная закупка оружия полностью отключена");
    }
    
    private async Task CheckForUpdatesAsync()
    {
        const string releaseApiUrl = "https://api.github.com/repos/JekProGamer/RezEssentials/releases/latest";

        try
        {
            using var response = await UpdateHttpClient.GetAsync(releaseApiUrl).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var release = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);

            if (!release.RootElement.TryGetProperty("tag_name", out var tagElement))
                return;

            var latestTag = tagElement.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(latestTag))
                return;

            var latestVersionText = latestTag.TrimStart('v', 'V');
            if (!Version.TryParse(ModuleVersion, out var currentVersion) ||
                !Version.TryParse(latestVersionText, out var latestVersion))
            {
                Console.WriteLine($"[RezTop] Не удалось сравнить версии плагина: текущая {ModuleVersion}, последняя {latestTag}");
                return;
            }

            if (latestVersion <= currentVersion)
            {
                Console.WriteLine($"[RezTop] Reztop-essentials обновлён до последней версии ({ModuleVersion})");
                return;
            }

            var releaseUrl = release.RootElement.TryGetProperty("html_url", out var urlElement)
                ? urlElement.GetString()
                : null;

            Console.WriteLine("==================================================");
            Console.WriteLine("[RezTop] ДОСТУПНО ОБНОВЛЕНИЕ Reztop-essentials!");
            Console.WriteLine($"[RezTop] Установленная версия: {ModuleVersion}");
            Console.WriteLine($"[RezTop] Последняя версия: {latestVersion}");
            Console.WriteLine($"[RezTop] Скачать: {releaseUrl ?? "https://github.com/JekProGamer/RezEssentials/releases/latest"}");
            Console.WriteLine("[RezTop] Обновление не устанавливается автоматически.");
            Console.WriteLine("==================================================");
        }
        catch (Exception ex)
        {
            // Недоступность GitHub не должна влиять на работу игровых функций.
            Console.WriteLine($"[RezTop] Не удалось проверить обновление Reztop-essentials: {ex.Message}");
        }
    }

    public override void Unload(bool hotReload)
    {
        BlockPeerListHook.Uninstall(Logger);

        if (_serviceProvider is null)
            return;
        
        var rapidFire = _serviceProvider.GetRequiredService<RapidFire>();
        
        // Remove the legacy redirect hook used by Reflect / ReflectSafe.
#pragma warning disable CS0618
        VirtualFunctions.CBaseEntity_TakeDamageOldFunc.Unhook(rapidFire.OnTakeDamage, HookMode.Pre);
#pragma warning restore CS0618
        
        var weaponRestrict = _serviceProvider.GetRequiredService<WeaponRestrict>();
        VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(weaponRestrict.OnWeaponCanAcquire, HookMode.Pre);

        foreach (var command in _blockedPurchaseCommands)
            RemoveCommandListener(command, BlockWeaponPurchaseCommand, HookMode.Pre);
        _blockedPurchaseCommands.Clear();
        
        var teleportFix = _serviceProvider.GetRequiredService<TeleportFix>();
        RunCommand.Unhook(teleportFix.RunCommand, HookMode.Pre);
        
        base.Unload(hotReload);
    }
}