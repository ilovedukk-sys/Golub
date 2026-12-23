using System;

namespace Golub.Client
{
    /// <summary>
    /// Четыре картинки, по которым собеседники голосом проверяют, что их никто не подслушивает: у обоих они должны совпасть.
    /// </summary>
    internal static class CallEmoji
    {
        // Порядок у всех приложений Telegram одинаков. Таблица взята из TDLib (Boost Software License 1.0).
        private static readonly string[] All = (
            "😉 😍 😛 😭 😱 😡 😎 😴 😵 😈 😬 😇 😏 👮 👷 💂 👶 👨 👩 👴 👵 😻 😽 🙀 "
            + "👺 🙈 🙉 🙊 💀 👽 💩 🔥 💥 💤 👂 👀 👃 👅 👄 👍 👎 👌 👊 ✌ ✋ 👐 👆 👇 "
            + "👉 👈 🙏 👏 💪 🚶 🏃 💃 👫 👪 👬 👭 💅 🎩 👑 👒 👟 👞 👠 👕 👗 👖 👙 👜 "
            + "👓 🎀 💄 💛 💙 💜 💚 💍 💎 🐶 🐺 🐱 🐭 🐹 🐰 🐸 🐯 🐨 🐻 🐷 🐮 🐗 🐴 🐑 "
            + "🐘 🐼 🐧 🐥 🐔 🐍 🐢 🐛 🐝 🐜 🐞 🐌 🐙 🐚 🐟 🐬 🐋 🐐 🐊 🐫 🍀 🌹 🌻 🍁 "
            + "🌾 🍄 🌵 🌴 🌳 🌞 🌚 🌙 🌎 🌋 ⚡ ☔ ❄ ⛄ 🌀 🌈 🌊 🎓 🎆 🎃 👻 🎅 🎄 🎁 "
            + "🎈 🔮 🎥 📷 💿 💻 ☎ 📡 📺 📻 🔉 🔔 ⏳ ⏰ ⌚ 🔒 🔑 🔎 💡 🔦 🔌 🔋 🚿 🚽 "
            + "🔧 🔨 🚪 🚬 💣 🔫 🔪 💊 💉 💰 💵 💳 ✉ 📫 📦 📅 📁 ✂ 📌 📎 ✒ ✏ 📐 📚 "
            + "🔬 🔭 🎨 🎬 🎤 🎧 🎵 🎹 🎻 🎺 🎸 👾 🎮 🃏 🎲 🎯 🏈 🏀 ⚽ ⚾ 🎾 🎱 🏉 🎳 "
            + "🏁 🏇 🏆 🏊 🏄 ☕ 🍼 🍺 🍷 🍴 🍕 🍔 🍟 🍗 🍱 🍚 🍜 🍡 🍳 🍞 🍩 🍦 🎂 🍰 "
            + "🍪 🍫 🍭 🍯 🍎 🍏 🍊 🍋 🍒 🍇 🍉 🍓 🍑 🍌 🍐 🍍 🍆 🍅 🌽 🏡 🏥 🏦 ⛪ 🏰 "
            + "⛺ 🏭 🗻 🗽 🎠 🎡 ⛲ 🎢 🚢 🚤 ⚓ 🚀 ✈ 🚁 🚂 🚋 🚎 🚌 🚙 🚗 🚕 🚛 🚨 🚔 "
            + "🚒 🚑 🚲 🚠 🚜 🚦 ⚠ 🚧 ⛽ 🎰 🗿 🎪 🎭 🇯🇵 🇰🇷 🇩🇪 🇨🇳 🇺🇸 🇫🇷 🇪🇸 🇮🇹 🇷🇺 🇬🇧 1⃣ "
            + "2⃣ 3⃣ 4⃣ 5⃣ 6⃣ 7⃣ 8⃣ 9⃣ 0⃣ 🔟 ❗ ❓ ♥ ♦ 💯 🔗 🔱 🔴 🔵 🔶 🔷").Split(' ');

        /// <param name="hash">SHA-256 от ключа и открытого числа звонящего.</param>
        public static string[] Of(byte[] hash)
        {
            var result = new string[4];
            for (var i = 0; i < result.Length; i++)
            {
                ulong number = 0;
                for (var j = 0; j < 8; j++)
                    number = number << 8 | hash[i * 8 + j];
                result[i] = All[(int)((number & long.MaxValue) % (ulong)All.Length)];
            }
            return result;
        }
    }
}
