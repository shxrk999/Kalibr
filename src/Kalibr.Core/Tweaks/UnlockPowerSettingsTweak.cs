using Kalibr.Core.Changes;
using Kalibr.Core.Registry;

namespace Kalibr.Core.Tweaks;

public sealed class UnlockPowerSettingsTweak : Tweak
{
    private const string PowerSettingsRoot = @"HKLM\SYSTEM\CurrentControlSet\Control\Power\PowerSettings";
    private const uint Hide = 1;

    // Активные записи Power plan unlock.reg. Меняется только флаг видимости.
    private static readonly string[] Paths =
    {
        @"19cbb8fa-5279-450e-9fac-8a3d5fedd0c1\12bbebe6-58d6-4636-95bb-3217ef867c1a",
        @"245d8541-3943-4422-b025-13a784f679b7",
        @"2a737441-1930-4402-8d77-b2bebba308a3\0853a681-27c8-4100-a2fd-82013e970683",
        @"2a737441-1930-4402-8d77-b2bebba308a3\48e6b7a6-50f5-4782-a5d4-53bb8f07e226",
        @"2a737441-1930-4402-8d77-b2bebba308a3\d4e98f31-5ffe-4ce1-be31-1b38b384c009",
        @"44f3beca-a7c0-460e-9df2-bb8b99e0cba6\3619c3f2-afb2-4afc-b0e9-e7fef372de36",
        @"4faab71a-92e5-4726-b531-224559672d19",
        @"501a4d13-42af-4429-9fd1-a8218c268e20\ee12f906-d277-404b-b6da-e5fa1a576df5",
        @"5fb4938d-1ee8-4b0f-9a3c-5036b0ab995c\dd848b2a-8a5d-4451-9ae2-39cd41658f6c",
        @"68afb2d9-ee95-47a8-8f50-4115088073b1",
        @"f15576e8-98b7-4186-b944-eafa664402d9",
        @"8619b916-e004-4dd8-9b66-dae86f806698\468fe7e5-1158-46ec-88bc-5b96c9e44fd0",
        @"8619b916-e004-4dd8-9b66-dae86f806698\49cb11a5-56e2-4afb-9d38-3df47872e21b",
        @"8619b916-e004-4dd8-9b66-dae86f806698\60c07fe1-0556-45cf-9903-d56e32210242",
        @"8619b916-e004-4dd8-9b66-dae86f806698\82011705-fb95-4d46-8d35-4042b1d20def",
        @"8619b916-e004-4dd8-9b66-dae86f806698\9fe527be-1b70-48da-930d-7bcf17b44990",
        @"8619b916-e004-4dd8-9b66-dae86f806698\c763ee92-71e8-4127-84eb-f6ed043a3e3d",
        @"9596fb26-9850-41fd-ac3e-f7c3c00afd4b\03680956-93bc-4294-bba6-4e0f09bb717f",
        @"9596fb26-9850-41fd-ac3e-f7c3c00afd4b\10778347-1370-4ee0-8bbd-33bdacaade49",
        @"9596fb26-9850-41fd-ac3e-f7c3c00afd4b\34c7b99f-9a6d-4b3c-8dc7-b6693b78cef4",
        @"de830923-a562-41af-a086-e3a2c6bad2da\13d09884-f74e-474a-a852-b6bde8ad03a8",
        @"de830923-a562-41af-a086-e3a2c6bad2da\5c5bb349-ad29-4ee2-9d0b-2b25270f7a81",
        @"de830923-a562-41af-a086-e3a2c6bad2da\e69653ca-cf7f-4f05-aa73-cb833fa90ad4",
        @"54533251-82be-4824-96c1-47b60b740d00\75b0ae3f-bce0-45a7-8c89-c9611c25e100",
        @"54533251-82be-4824-96c1-47b60b740d00\893dee8e-2bef-41e0-89c6-b55d0929964c",
        @"54533251-82be-4824-96c1-47b60b740d00\94d3a615-a899-4ac5-ae2b-e4d8f634367f",
        @"54533251-82be-4824-96c1-47b60b740d00\bc5038f7-23e0-4960-96da-33abaf5935ec",
    };

    public override string Id => "power-settings-visible";
    public override string Title => "Показать скрытые параметры электропитания";
    public override string Description => "Показывает параметры из списка Astro Crew в панели управления Windows. Значения самих параметров не меняются.";
    public override bool IsRecommended(TweakContext ctx) => false;

    public override IEnumerable<IChange> Changes(TweakContext ctx) => VisibilityChanges(ctx, Paths);

    internal static IEnumerable<IChange> UsbChanges(TweakContext ctx) =>
        VisibilityChanges(ctx, Paths.Where(path => path.StartsWith(PowerGuids.SubUsb + "\\", StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<IChange> VisibilityChanges(TweakContext ctx, IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            string key = PowerSettingsRoot + "\\" + path;
            if (ctx.Registry.GetValue(key, "Attributes") is { Kind: RegKind.DWord, Data: int attributes })
            {
                string setting = ctx.Registry.GetValue(key, "FriendlyName")?.Data as string ?? path;
                if (setting.StartsWith('@'))
                {
                    setting = path;
                }

                string title = path switch
                {
                    @"2a737441-1930-4402-8d77-b2bebba308a3\0853a681-27c8-4100-a2fd-82013e970683" => "Показать тайм-аут приостановки USB-концентратора",
                    @"2a737441-1930-4402-8d77-b2bebba308a3\48e6b7a6-50f5-4782-a5d4-53bb8f07e226" => "Показать параметр временного отключения USB-порта",
                    @"2a737441-1930-4402-8d77-b2bebba308a3\d4e98f31-5ffe-4ce1-be31-1b38b384c009" => "Показать параметр энергосбережения линии USB 3",
                    _ => $"Показать параметр «{setting}»",
                };
                yield return RegU(ctx, key, "Attributes", unchecked((uint)attributes) & ~Hide, title);
            }
        }
    }
}
