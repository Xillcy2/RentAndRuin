using Meitou.Modding;
using Meitou.Simulation;
using RentAndRuin.Core;

namespace RentAndRuin.Game;

/// <summary>
/// The collectors' conversation (RentAndRuin.mod's DIALOGUE "Debt collectors demand"): the replies are gated by these conditions and run these
/// effects (codes in <see cref="Ids"/>). Conditions may also run on the window thread (the game's dry-run pick for the right-click menu): they only
/// read. Effects run serially in the dialogue step (while the conversation window pauses the game, so a queued mod command would wait): they call
/// the rent system directly.
/// </summary>
internal static class DialogueCodes
{
    internal static void Register(ModContext c)
    {
        c.AddDialogueCondition(Ids.ConditionCanPayAll, check => check.Matches(Talk(check.World) is { } t && t.Purse >= t.Balance));
        c.AddDialogueCondition(Ids.ConditionCanPayShare, check => check.Matches(Talk(check.World) is { } t && t.Purse >= t.Share && t.Share < t.Balance));
        c.AddDialogueCondition(Ids.ConditionHasMoney, check => check.Matches(Talk(check.World) is { Purse: > 0 }));
        c.AddDialogueEffect(Ids.EffectPayAll, act => Answer(act, TalkChoice.PayAll));
        c.AddDialogueEffect(Ids.EffectPayShare, act => Answer(act, TalkChoice.PayInstallment));
        c.AddDialogueEffect(Ids.EffectAllIHave, act => Answer(act, TalkChoice.AllIHave));
        c.AddDialogueEffect(Ids.EffectRefuse, act => Answer(act, TalkChoice.Refuse));
    }

    /// <summary>The visit's numbers now: the purse, the debt's balance and the week's share. Null when no visit is talking.</summary>
    static (long Purse, long Balance, long Share)? Talk(World world)
    {
        if (RentSystem.Current?.Published is not { Visit: { } v }) return null;
        return (world.Player.Money, v.Balance, v.Share);
    }

    static void Answer(DialogueAct act, TalkChoice choice)
    {
        try
        {
            RentSystem.Current?.Answer(act.World, choice, act.Speaker, act.Target);
        }
        catch (Exception e)
        {
            RentMod.LogError($"talk answer {choice}: {e.GetType().Name}: {e.Message}");
        }
    }
}
