using Microsoft.UI.Xaml;

namespace MoveIt;

public sealed partial class MainWindow
{
    /// a tool tile keeps its place in the Store edition, but explains why it is not included instead of opening
    RoutedEventHandler Gate(StoreFeature f, RoutedEventHandler real) =>
        StoreEdition.Allows(f) ? real : async (_, _) => await Msg("Not in the Store edition", StoreEdition.Explain(f));
}
