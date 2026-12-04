using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Cvars.Validators;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Utils;
using CSSharpUtils.Extensions;
using CSSharpUtils.Utils;

namespace hvhgg_essentials.Features;

public class WeaponRestrict
{
    private readonly Plugin _plugin;
    private readonly Dictionary<string, Tuple<ItemDefinition, int>> _weaponPrices = new()
    {
        { "weapon_ssg08", new Tuple<ItemDefinition, int>(ItemDefinition.SSG_08, 1700) },
        { "weapon_awp", new Tuple<ItemDefinition, int>(ItemDefinition.AWP, 4750) },
        { "weapon_scar20", new Tuple<ItemDefinition, int>(ItemDefinition.SCAR_20, 5000) },
        { "weapon_g3sg1", new Tuple<ItemDefinition, int>(ItemDefinition.G3SG1, 5000) },
    };
    private readonly Dictionary<uint, float> _lastWeaponRestrictPrint = new();
    public static readonly FakeConVar<int> hvh_restrict_awp = new("hvh_restrict_awp", "Ограничить количество AWP для каждой команды", -1, ConVarFlags.FCVAR_REPLICATED, new RangeValidator<int>(-1, int.MaxValue));
    public static readonly FakeConVar<int> hvh_restrict_scout = new("hvh_restrict_scout", "Ограничить количество Scout для каждой команды", -1, ConVarFlags.FCVAR_REPLICATED, new RangeValidator<int>(-1, int.MaxValue));
    public static readonly FakeConVar<int> hvh_restrict_auto = new("hvh_restrict_auto", "Ограничить количество автоснайперов для каждой команды", -1, ConVarFlags.FCVAR_REPLICATED, new RangeValidator<int>(-1, int.MaxValue));
    public static readonly FakeConVar<string> hvh_bypass_weapon_restrict_flag = new("hvh_bypass_weapon_restrict_flag", "Флаг доступа для обхода ограничений оружия", "");

    public WeaponRestrict(Plugin plugin)
    {
        _plugin = plugin;
        _plugin.RegisterFakeConVars(this);
        hvh_restrict_awp.Value = _plugin.Config.AllowedAwpCount;
        hvh_restrict_scout.Value = _plugin.Config.AllowedScoutCount;
        hvh_restrict_auto.Value = _plugin.Config.AllowedAutoSniperCount;
        hvh_bypass_weapon_restrict_flag.Value = _plugin.Config.WeaponRestrictBypassFlags;
    }

    public HookResult OnWeaponCanAcquire(DynamicHook hook)
    {
        var itemServices = hook.GetParam<CCSPlayer_ItemServices>(0);
        var econItemView = hook.GetParam<CEconItemView>(1);
        var acquireMethod = hook.GetParam<AcquireMethod>(2);

        // Запрещаем только штатную покупку. Подбор с земли и выдача оружия плагинами
        // не блокируются этим условием.
        if (acquireMethod is AcquireMethod.Buy or AcquireMethod.BuyWithCtrl)
        {
            hook.SetReturn(AcquireResult.NotAllowedForPurchase);
            return HookResult.Stop;
        }

        var itemDefIndex = econItemView.ItemDefinitionIndex;
        var item = _weaponPrices.FirstOrDefault(kv => (ushort)kv.Value.Item1 == itemDefIndex).Key;

        if (item == null)
            return HookResult.Continue;

        var player = itemServices.Pawn.Value.Controller.Value!.As<CCSPlayerController>();

        if (!player.IsPlayer())
            return HookResult.Continue;

        if (hvh_bypass_weapon_restrict_flag.Value != "" &&
            hvh_bypass_weapon_restrict_flag.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(flag => AdminManager.PlayerHasPermissions(player, flag)))
            return HookResult.Continue;

        var weaponsInTeam = GetWeaponCountInTeam(item, player.Team);
        var allowedWeapons = GetAllowedWeaponCount(item);
        var willExceedLimits = allowedWeapons != -1 && weaponsInTeam + 1 > allowedWeapons;

        if (!willExceedLimits)
            return HookResult.Continue;

        if (!_lastWeaponRestrictPrint.TryGetValue(player.Pawn.Index, out var lastPrintTime) ||
            lastPrintTime + 10 <= Server.CurrentTime)
        {
            player.PrintToChat($"{ChatUtils.FormatMessage(_plugin.Config.ChatPrefix)} {ChatColors.Red}{item}{ChatColors.Default} ограничивается {ChatColors.Red}{allowedWeapons}{ChatColors.Default} на каждую команду!");
            _lastWeaponRestrictPrint[player.Pawn.Index] = Server.CurrentTime;
        }

        hook.SetReturn(acquireMethod == AcquireMethod.PickUp ? AcquireResult.InvalidItem : AcquireResult.AlreadyOwned);
        return HookResult.Stop;
    }

    private int GetAllowedWeaponCount(string item)
    {
        return item switch
        {
            "weapon_awp" => hvh_restrict_awp.Value,
            "weapon_ssg08" => hvh_restrict_scout.Value,
            "weapon_scar20" or "weapon_g3sg1" => hvh_restrict_auto.Value,
            _ => -1
        };
    }

    private int GetWeaponCountInTeam(string item, CsTeam team)
    {
        var targetDefinition = (ushort)_weaponPrices[item].Item1;
        var weaponCount = 0;

        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !player.IsValid || player.TeamNum != (byte)team)
                continue;

            var pawnHandle = player.PlayerPawn;
            if (!pawnHandle.IsValid)
                continue;

            var pawn = pawnHandle.Value;
            if (pawn == null || !pawn.IsValid)
                continue;

            var weaponServices = pawn.WeaponServices;
            if (weaponServices == null)
                continue;

            var weapons = weaponServices.MyWeapons;
            if (weapons == null)
                continue;

            foreach (var weaponHandle in weapons)
            {
                if (!weaponHandle.IsValid)
                    continue;

                var weaponEntity = weaponHandle.Value;
                if (weaponEntity == null || !weaponEntity.IsValid)
                    continue;

                var attributeManager = weaponEntity.AttributeManager;
                if (attributeManager == null)
                    continue;

                var itemView = attributeManager.Item;
                if (itemView == null)
                    continue;

                if (itemView.ItemDefinitionIndex == targetDefinition)
                    weaponCount++;
            }
        }

        return weaponCount;
    }
}
