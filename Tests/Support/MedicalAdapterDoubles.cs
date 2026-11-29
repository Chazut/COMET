using Comet.Core;

namespace EFT
{
    public partial class Player
    {
        public string ProfileId = "pmc";

        public class MedsController : Hands, IMedsController
        {
            public Player _player = null!;

            public class MedsInHandsOperation
            {
                public MedsController _controller = null!;
                public Queue<EBodyPart> _bodyPartQueue = new();
                public bool HaveToContinue() => _bodyPartQueue.Count > 0;
            }
        }
    }
}

namespace Comet.Client
{
    internal sealed class ReplayGestures
    {
        public string? Treatment;
        public static string? TreatmentInProgress(MedicalTrace trace) => throw Unexpected();
        public string? Observe(MedicalTrace trace) => throw Unexpected();
        public string? Observe(SurgeryInterruptionTrace trace) => throw Unexpected();
        internal static Exception Unexpected() => new InvalidOperationException("Replay work without a subscriber");
    }

    public sealed partial class Plugin
    {
        private static bool RecordingGestures => false;
        private void PublishGesture(BotState bot, string feature, string decision) => throw ReplayGestures.Unexpected();
        private void ReplayActivity(BotState bot, string feature, ref string? active, string? next) => throw ReplayGestures.Unexpected();
    }
}
