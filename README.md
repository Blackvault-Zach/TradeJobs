# TradeJobs

A code mod for [Meitou](https://github.com/VlcekM/MeitouClient), the open reimplementation of Kenshi's engine. It does nothing in the original game.

Two automatic jobs that do your trading: a **Seller** carries goods from a storage to a trader and sells them, a **Buyer** buys a trader's stock and carries it into a storage.

## Use

Select characters, click one of your storages, press **Assign seller** or **Assign buyer**. Open the S (or B) button in the job row: add items, press **Select trader**, click the shopkeeper, press SET.

## Features

- Item list in priority order: search by name or add a whole type (weapons, armour, crossbows, robotic limbs), each entry with its own switch
- Per-item options: keep N in the storage (seller) / buy until the storage holds N (buyer), grade limits
- Never-sell list
- Trader rules: chosen or nearest trader, trip time limit, distance limit, town limit, moving on when a trader is closed, broke or sold out
- Wait rules: minimum item count, load value, nearly full storage, full inventory; buyers wait until they can fill their inventory or the storage has room
- Avoids towns whose guards would attack the character (worked out per character from the town's spawn data), with avoid and bypass lists
- Very far trader: when the trader is over 20000 units away and a much closer, non-hostile town has no shopkeepers loaded, the character asks whether to walk there first
- Copy one setup to every seller
- Stats panel on the HUD: state, trip steps, totals, estimated time, reasons for waiting or stopping
- UIs for both the Meitou and Faithful interface styles
- Multiplayer: commands and views are networked

## Install

Subscribe on the Steam Workshop, or copy the built `TradeJobs` folder (`TradeJobs.dll`, `meitou.json`, `TradeJobs.mod`) into `Kenshi/mods/`. Requires Meitou 0.31 or later.

## Build

Needs the .NET SDK and the `Meitou.References` NuGet package (version in `Directory.Build.props`). `dotnet build` copies the result into `Kenshi/mods/TradeJobs` if the Kenshi folder is found (set `KENSHI_PATH` otherwise).

## Notes

Not heavily tested: please report bugs as issues. If you want to use this mod as part of a compilation, feel free to, with a credit.
