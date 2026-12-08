using OpenUtauMobile.ViewModels;

namespace OpenUtauMobile.Views;

public partial class AssistantPage : ContentPage
{
    private readonly AssistantViewModel _viewModel;

    public AssistantPage()
    {
        InitializeComponent();
        _viewModel = (AssistantViewModel)BindingContext;
        _viewModel.Messages.CollectionChanged += (_, _) => ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (_viewModel.Messages.Count == 0)
        {
            return;
        }
        var last = _viewModel.Messages[^1];
        MainThread.BeginInvokeOnMainThread(() => MessagesView.ScrollTo(last, position: ScrollToPosition.End, animate: false));
    }

    private void Send_Clicked(object sender, EventArgs e) => _viewModel.Send();

    private void Send_Completed(object sender, EventArgs e) => _viewModel.Send();

    private void New_Clicked(object sender, EventArgs e) => _viewModel.NewSession();

    private void Cancel_Clicked(object sender, EventArgs e) => _viewModel.Cancel();

    private async void Model_Clicked(object sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new AssistantModelPage(() => _viewModel.RefreshModel()));
    }
}
