using System;
using System.Linq;
using OpenUtau.Core.Assistant.Agents;
using OpenUtau.Core.Util;

namespace OpenUtauMobile.Views;

public partial class AssistantModelPage : ContentPage
{
    private readonly Action? _onSaved;

    public AssistantModelPage(Action? onSaved = null)
    {
        InitializeComponent();
        _onSaved = onSaved;
        Prefill();
    }

    /// <summary>把已经保存过的渠道填回表单，方便只改 Key 或模型名。</summary>
    private void Prefill()
    {
        try
        {
            var channel = AgentModelCatalog.Channels.FirstOrDefault();
            if (channel == null)
            {
                return;
            }
            EntryName.Text = channel.Name;
            EntryEndpoint.Text = channel.Endpoint;
            var model = AgentModelCatalog.Models.FirstOrDefault(m => m.ChannelId == channel.Id);
            if (model != null)
            {
                EntryModel.Text = model.Model;
            }
            var key = channel.ResolveKey();
            if (!string.IsNullOrEmpty(key))
            {
                EntryKey.Text = key;
            }
            LabelHint.Text = "已存在渠道，保存会覆盖它。";
        }
        catch (Exception e)
        {
            LabelHint.Text = "读取旧配置失败：" + e.Message;
        }
    }

    private async void Save_Clicked(object sender, EventArgs e)
    {
        var name = EntryName.Text?.Trim();
        var endpoint = EntryEndpoint.Text?.Trim();
        var modelId = EntryModel.Text?.Trim();
        var key = EntryKey.Text?.Trim();

        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(modelId))
        {
            LabelHint.Text = "Base URL 和模型 ID 不能为空。";
            return;
        }
        if (!AgentModelCatalog.IsChannelEndpoint(endpoint))
        {
            LabelHint.Text = "Base URL 必须是 http(s) 地址，且不含用户名、查询参数或片段。";
            return;
        }

        try
        {
            var existing = AgentModelCatalog.Channels.FirstOrDefault();
            var channelId = existing?.Id ?? Guid.NewGuid().ToString("N");
            var channel = new AgentModelChannel(channelId, string.IsNullOrWhiteSpace(name) ? "自定义服务" : name, endpoint);
            if (!string.IsNullOrEmpty(key))
            {
                channel = channel.WithNewKey(key);
            }
            else if (existing != null)
            {
                channel = existing with { Name = channel.Name, Endpoint = endpoint };
            }
            else
            {
                channel = channel with { AllowAnonymous = true };
            }

            var draft = channel.CreateModelDraft(modelId);
            var model = draft with { DisplayName = modelId };
            var existingModel = AgentModelCatalog.Models.FirstOrDefault(m => m.Id == draft.Id);
            if (existingModel != null)
            {
                model = existingModel with { Model = modelId, DisplayName = modelId };
            }

            AgentModelCatalog.SaveChannel(channel, new[] { model });
            AgentModelCatalog.SetModelSlots(model.Id, "", Array.Empty<AgentSubAgentModelChoice>());
            Preferences.Save();

            _onSaved?.Invoke();
            LabelHint.Text = "已保存。";
            await Navigation.PopModalAsync();
        }
        catch (Exception ex)
        {
            LabelHint.Text = "保存失败：" + ex.Message;
        }
    }

    private async void Cancel_Clicked(object sender, EventArgs e)
    {
        await Navigation.PopModalAsync();
    }
}
