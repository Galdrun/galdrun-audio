using Avalonia.Controls;

namespace Multiroom.App;

public partial class CollectionsView : UserControl
{
    public CollectionsView()
    {
        InitializeComponent();
        foreach (var list in new[] { FavoriteList, RecommendationList })
        {
            list.ItemTapped += item => { if (item is MediaRow row) Model?.Open(row); };
            list.ItemHeld += item => item is MediaRow row && Model is { } model && model.MoreLike(row);
        }
    }

    private CollectionsViewModel? Model => DataContext as CollectionsViewModel;
}
