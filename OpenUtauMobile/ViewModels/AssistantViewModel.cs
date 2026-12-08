using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using OpenUtau.Core;
using OpenUtau.Core.Assistant;
using OpenUtau.Core.Assistant.Agents;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace OpenUtauMobile.ViewModels
{
    /// <summary>助手会话里的一条消息。</summary>
    public class AssistantMessageItem : ReactiveObject
    {
        [Reactive] public string Role { get; set; } = "assistant";
        [Reactive] public string Text { get; set; } = string.Empty;

        public bool IsUser => Role == "user";
        public bool IsTool => Role == "tool";
        public bool IsAssistant => Role == "assistant";

        /// <summary>气泡底色：用户消息用强调色，其余用中性色。</summary>
        public Microsoft.Maui.Graphics.Color BubbleColor => IsUser
            ? Microsoft.Maui.Graphics.Color.FromArgb("#2F6FED")
            : Microsoft.Maui.Graphics.Color.FromArgb("#2A2C31");

        /// <summary>气泡对齐：用户靠右，其余靠左。</summary>
        public Microsoft.Maui.Controls.LayoutOptions Align => IsUser
            ? Microsoft.Maui.Controls.LayoutOptions.End
            : Microsoft.Maui.Controls.LayoutOptions.Start;
    }

    /// <summary>
    /// 智能助手页面的视图模型：把 Core 里的 AgentLoopRuntime 事件流映射成消息列表。
    /// </summary>
    public partial class AssistantViewModel : ReactiveObject
    {
        readonly SubAgentManager manager;
        readonly AgentLoopRuntime runtime;
        AssistantMessageItem? streaming;

        public ObservableCollection<AssistantMessageItem> Messages { get; } = new();

        [Reactive] public string Input { get; set; } = string.Empty;
        [Reactive] public bool IsBusy { get; set; }
        [Reactive] public string Status { get; set; } = "就绪";
        [Reactive] public string ModelName { get; set; } = "未配置模型";
        [Reactive] public bool CanSend { get; set; }

        public AssistantViewModel()
        {
            // 工具要在 UI 线程上改工程，这里把回调切回主线程。
            manager = new SubAgentManager(dispatch: action => MainThread.InvokeOnMainThreadAsync(action));
            runtime = new AgentLoopRuntime(manager, AssistantToolRegistryPort.Shared);
            runtime.Event += OnEvent;
            RefreshModel();
            LoadTranscript();
        }

        public bool HasModel => runtime.CurrentModel is { IsValid: true };

        public void RefreshModel()
        {
            var model = runtime.CurrentModel;
            ModelName = model is { IsValid: true } ? model.Name : "未配置模型";
            runtime.RefreshModels();
            this.RaisePropertyChanged(nameof(HasModel));
        }

        void LoadTranscript()
        {
            Messages.Clear();
            foreach (var item in runtime.Transcript)
            {
                Messages.Add(new AssistantMessageItem { Role = item.Role, Text = item.Text });
            }
            if (Messages.Count == 0)
            {
                Messages.Add(new AssistantMessageItem
                {
                    Role = "tool",
                    Text = "可以直接说：把第 1 轨第 3 小节的音符整体降 2 个半音，或者「看看这个工程有什么问题」。",
                });
            }
        }

        void OnEvent(AgentLoopEvent e)
        {
            MainThread.BeginInvokeOnMainThread(() => Apply(e));
        }

        void Apply(AgentLoopEvent e)
        {
            switch (e.Kind)
            {
                case AgentLoopEventKind.UserMessage:
                    Messages.Add(new AssistantMessageItem { Role = "user", Text = e.Text });
                    streaming = null;
                    break;
                case AgentLoopEventKind.TextDelta:
                    if (streaming == null)
                    {
                        streaming = new AssistantMessageItem { Role = "assistant", Text = string.Empty };
                        Messages.Add(streaming);
                    }
                    streaming.Text += e.Text;
                    break;
                case AgentLoopEventKind.ReasoningDelta:
                    break;
                case AgentLoopEventKind.AssistantMessage:
                    if (streaming != null)
                    {
                        streaming.Text = e.Text;
                        streaming = null;
                    }
                    else if (!string.IsNullOrWhiteSpace(e.Text))
                    {
                        Messages.Add(new AssistantMessageItem { Role = "assistant", Text = e.Text });
                    }
                    break;
                case AgentLoopEventKind.ToolStarted:
                    streaming = null;
                    Messages.Add(new AssistantMessageItem { Role = "tool", Text = "▶ " + e.Text });
                    break;
                case AgentLoopEventKind.ToolResult:
                    Messages.Add(new AssistantMessageItem
                    {
                        Role = "tool",
                        Text = (e.Success ? "✓ " : "✗ ") + e.Text,
                    });
                    break;
                case AgentLoopEventKind.Status:
                    Status = e.Text;
                    break;
                case AgentLoopEventKind.Usage:
                    break;
                case AgentLoopEventKind.Finished:
                    IsBusy = false;
                    Status = "完成";
                    streaming = null;
                    break;
                case AgentLoopEventKind.Failed:
                    IsBusy = false;
                    Status = "失败：" + e.Text;
                    streaming = null;
                    if (!string.IsNullOrWhiteSpace(e.Diagnostic))
                    {
                        Messages.Add(new AssistantMessageItem { Role = "tool", Text = "✗ " + e.Diagnostic });
                    }
                    break;
                case AgentLoopEventKind.Cancelled:
                    IsBusy = false;
                    Status = "已取消";
                    streaming = null;
                    break;
                case AgentLoopEventKind.SessionChanged:
                    RefreshModel();
                    break;
            }
        }

        public void Send()
        {
            var text = Input?.Trim();
            if (string.IsNullOrEmpty(text) || IsBusy)
            {
                return;
            }
            if (!HasModel)
            {
                Status = "请先在「模型设置」里配置一个 OpenAI 兼容模型";
                return;
            }
            AssistantToolRegistry.Context = BuildContext();
            Input = string.Empty;
            IsBusy = true;
            Status = "正在思考…";
            try
            {
                runtime.Send(text);
            }
            catch (Exception e)
            {
                IsBusy = false;
                Status = e.Message;
            }
        }

        public void NewSession()
        {
            _ = NewSessionAsync();
        }

        async Task NewSessionAsync()
        {
            try
            {
                await runtime.NewSessionAsync();
                streaming = null;
                LoadTranscript();
                Status = "新会话";
            }
            catch (Exception e)
            {
                Status = e.Message;
            }
        }

        public void Cancel()
        {
            try
            {
                runtime.Cancel();
                IsBusy = false;
                Status = "已取消";
            }
            catch (Exception e)
            {
                Status = e.Message;
            }
        }

        /// <summary>把当前工程作为工具上下文；一期暂不接入钢琴卷帘的选区。</summary>
        static AssistantContext BuildContext()
        {
            try
            {
                var project = DocManager.Inst.Project;
                if (project == null)
                {
                    return AssistantContext.Empty;
                }
                return new AssistantContext
                {
                    Project = project,
                    SelectedTrack = project.tracks.FirstOrDefault(),
                };
            }
            catch
            {
                return AssistantContext.Empty;
            }
        }
    }
}
