namespace Radar
{
    using System;
    using System.Linq;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    internal static class WildwoodRewards
    {
        internal const string Name = "Omen Altar";
        private const string ChestRoot = "Metadata/Chests/LeagueAzmeri/";

        // The Steam terrain uses OmenChest in shrine rooms and LandmarkOmenChest at landmarks.
        // Match their templates and runtime variants under the same metadata path.
        internal static bool IsAltar(string path)
        {
            if (!path.StartsWith(ChestRoot, StringComparison.OrdinalIgnoreCase)) return false;

            var template = path.AsSpan(ChestRoot.Length);
            int suffix = template.IndexOf('_');
            if (suffix >= 0) template = template[..suffix];
            return template.Equals("OmenChest", StringComparison.OrdinalIgnoreCase) ||
                template.Equals("LandmarkOmenChest", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool CanShow(Entity entity) =>
            entity.IsValid && entity.TryGetComponent<Chest>(out var chest) && !chest.IsOpened &&
            (!entity.TryGetComponent<StateMachine>(out var stateMachine) ||
             !stateMachine.States.Any(state => state.Name == "disabled" && state.Value != 0));
    }
}
