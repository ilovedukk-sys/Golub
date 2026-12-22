using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Место обновления в последовательности: https://core.telegram.org/api/updates</summary>
    internal struct PtsRange
    {
        /// <summary>0 — общая последовательность личных чатов и обычных групп.</summary>
        public readonly long ChannelId;

        /// <summary>Счётчик после обновления.</summary>
        public readonly int Pts;

        /// <summary>Сколько событий в обновлении.</summary>
        public readonly int Count;

        public PtsRange(long channelId, int pts, int count)
        {
            ChannelId = channelId;
            Pts = pts;
            Count = count;
        }

        /// <returns>null для обновлений без pts.</returns>
        public static PtsRange? Of(UpdateBase update)
        {
            switch (update.Constructor)
            {
                case UpdateNewMessage.TLId:
                    return Common(((UpdateNewMessage)update).Pts, ((UpdateNewMessage)update).PtsCount);
                case UpdateEditMessage.TLId:
                    return Common(((UpdateEditMessage)update).Pts, ((UpdateEditMessage)update).PtsCount);
                case UpdateDeleteMessages.TLId:
                    return Common(((UpdateDeleteMessages)update).Pts, ((UpdateDeleteMessages)update).PtsCount);
                case UpdateReadHistoryInbox.TLId:
                    return Common(((UpdateReadHistoryInbox)update).Pts, ((UpdateReadHistoryInbox)update).PtsCount);
                case UpdateReadHistoryOutbox.TLId:
                    return Common(((UpdateReadHistoryOutbox)update).Pts, ((UpdateReadHistoryOutbox)update).PtsCount);
                case UpdateReadMessagesContents.TLId:
                    return Common(((UpdateReadMessagesContents)update).Pts, ((UpdateReadMessagesContents)update).PtsCount);
                case UpdatePinnedMessages.TLId:
                    return Common(((UpdatePinnedMessages)update).Pts, ((UpdatePinnedMessages)update).PtsCount);
                case UpdateWebPage.TLId:
                    return Common(((UpdateWebPage)update).Pts, ((UpdateWebPage)update).PtsCount);
                case UpdateFolderPeers.TLId:
                    return Common(((UpdateFolderPeers)update).Pts, ((UpdateFolderPeers)update).PtsCount);
                case UpdateMessageWidgetData.TLId:
                    return Common(((UpdateMessageWidgetData)update).Pts, ((UpdateMessageWidgetData)update).PtsCount);

                case UpdateNewChannelMessage.TLId:
                    var added = (UpdateNewChannelMessage)update;
                    return new PtsRange(PeerId.Of(added.Message).Id, added.Pts, added.PtsCount);
                case UpdateEditChannelMessage.TLId:
                    var edited = (UpdateEditChannelMessage)update;
                    return new PtsRange(PeerId.Of(edited.Message).Id, edited.Pts, edited.PtsCount);
                case UpdateDeleteChannelMessages.TLId:
                    var deleted = (UpdateDeleteChannelMessages)update;
                    return new PtsRange(deleted.ChannelId, deleted.Pts, deleted.PtsCount);
                case UpdatePinnedChannelMessages.TLId:
                    var pinned = (UpdatePinnedChannelMessages)update;
                    return new PtsRange(pinned.ChannelId, pinned.Pts, pinned.PtsCount);
                case UpdateChannelWebPage.TLId:
                    var page = (UpdateChannelWebPage)update;
                    return new PtsRange(page.ChannelId, page.Pts, page.PtsCount);
                default:
                    return null;
            }
        }

        private static PtsRange Common(int pts, int count)
        {
            return new PtsRange(0, pts, count);
        }
    }
}
