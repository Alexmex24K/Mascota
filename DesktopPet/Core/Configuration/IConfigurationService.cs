namespace DesktopPet.Core.Configuration;

/// <summary>
/// Loads and exposes every JSON-backed configuration document the pet uses.
/// Nothing in the engine should hardcode a tunable value — it should come
/// from here instead, so behaviour can be reshaped without a rebuild.
/// </summary>
public interface IConfigurationService
{
    PetSettings Settings { get; }
    BehaviourConfig Behaviour { get; }
    AnimationSheetConfig Animations { get; }

    void Load();
}
