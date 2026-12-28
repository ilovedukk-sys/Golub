using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Строка меню чата.</summary>
    public sealed class ChatAction
    {
        internal ChatAction(string title, Func<Task> run)
        {
            Title = title;
            Run = run;
        }

        public string Title { get; }
        internal Func<Task> Run { get; }
    }

    /// <summary>Что можно сделать с чатом, не открывая его.</summary>
    internal static class ChatMenu
    {
        /// <param name="folder">Папка, в которой открыто меню.</param>
        public static IReadOnlyList<ChatAction> Of(TelegramClient client, ISettingsHost host, PeerId id, int folder)
        {
            var actions = new List<ChatAction>();
            var chat = client.GetChat(id);
            if (chat == null)
                return actions; // пока палец держали, чат исчез
            var isSelf = id.IsUser && id.Id == client.Self?.Id;
            // У папок закреплённые свои, их задают правила папки.
            if (folder <= ChatListScreen.Archive)
                actions.Add(new ChatAction(chat.IsPinned ? Texts.Unpin : Texts.Pin, () => client.PinAsync(id, !chat.IsPinned)));
            if (chat.UnreadCount > 0 && chat.LastMessage != null)
                actions.Add(new ChatAction(Texts.MarkRead, () =>
                {
                    client.MarkRead(id, chat.LastMessage.Id());
                    return Task.FromResult(true);
                }));
            else
                actions.Add(new ChatAction(chat.IsMarkedUnread ? Texts.MarkRead : Texts.MarkUnread, () => client.MarkUnreadAsync(id, !chat.IsMarkedUnread)));
            if (!isSelf)
            {
                var isMuted = PeerRow.IsMuted(chat);
                actions.Add(new ChatAction(isMuted ? Texts.Unmute : Texts.Mute, () => client.SetMutedAsync(id, !isMuted)));
                var isArchived = chat.FolderId == ChatListScreen.Archive;
                actions.Add(new ChatAction(isArchived ? Texts.FromArchive : Texts.ToArchive, () => client.ArchiveAsync(id, !isArchived)));
            }
            var group = Rights.Leavable(client, id);
            if (group != null)
                actions.Add(new ChatAction(Texts.Leave(group), async () =>
                {
                    var deletesHistory = await AskLeavingAsync(host, group);
                    if (deletesHistory != null)
                        await client.LeaveAsync(id, deletesHistory.Value);
                }));
            else if (!id.IsChannel)
                actions.Add(new ChatAction(Texts.DeleteChat, () => DeleteAsync(client, host, id, isSelf)));
            return actions;
        }

        /// <summary>Переспрашивает перед выходом из канала или группы.</summary>
        /// <returns>null — пользователь передумал; иначе — удалить ли у себя переписку.</returns>
        public static async Task<bool?> AskLeavingAsync(ISettingsHost host, ChatBase group)
        {
            var channel = group as Channel;
            if (channel != null)
                return await host.ConfirmAsync(Texts.LeaveTitle(group), Texts.LeaveExplanation(channel), Texts.Leave(group)) ? false : (bool?)null;
            // Обычная группа сама из списка не исчезнет, а удалять переписку без спроса нельзя.
            var chosen = await host.ChooseAsync(Texts.LeaveTitle(group), new[] { Texts.LeaveAndKeep, Texts.LeaveAndDelete }, -1);
            return chosen < 0 ? (bool?)null : chosen == 1;
        }

        private static async Task DeleteAsync(TelegramClient client, ISettingsHost host, PeerId id, bool isSelf)
        {
            var title = Texts.DeleteChatTitle(isSelf ? Texts.SavedMessages : Texts.Title(client.GetTitle(id)));
            if (!id.IsUser || isSelf || client.GetUser(id.Id)?.Bot != false)
            {
                if (await host.ConfirmAsync(title, Texts.DeleteChatExplanation, Texts.DeleteAction))
                    await client.DeleteChatAsync(id, false);
                return;
            }
            var chosen = await host.ChooseAsync(title, new[] { Texts.DeleteChatForMe, Texts.DeleteChatForBoth }, -1);
            if (chosen >= 0)
                await client.DeleteChatAsync(id, chosen == 1);
        }
    }
}
