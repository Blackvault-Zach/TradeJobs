# Changelog

What changed in each version of TradeJobs, newest first.

## 0.0.5 (2026-12-24)

### Fixed
- Selling to another mod's merchant whose stock is full: he paid, but the goods disappeared. He now only buys what he has room for, and is tried again once he has
- After loading an older save, sellers and buyers could avoid traders because of what happened in the save played before

## 0.0.4 (2026-12-23)

- Items the jobs buy or take out to sell stack normally again; ones that stopped stacking in packs and storages are repaired when a save loads
- Buyers no longer put goods back into storage while a higher job in the list needs them for production
- Buyers check that a storage takes an item before buying it, and say so when it does not
- Fixed per-item storage selection getting stuck
- Traders too far away to reach within the trip time limit are no longer used; the character does not set out
- Trade log: local time on every line, and the reason that holds a character up right now is highlighted
- Warnings and reasons stay inside their windows at every resolution

## 0.0.3 (2026-12-21)

### Fixed
- The $ button was missing from the trader's item rows on Meitou 0.42 and later

## 0.0.2 (2026-12-19)

### Added
- Overflow storage for buyers and sellers: when the storage is full (buyer) or empty (seller), nearby storages are used, with an optional distance limit and a same-town or outpost limit
- Per-item storage for buyers: each item in the list can go into its own storage
- Wait rules can be set per character
- A game message when a buyer's storage is full
- Assign button in the storage window: opens a small menu to assign a Seller or a Buyer (the building panel buttons still work)
- A warning when you press SET with no trader chosen and the nearest-trader option off, since the job would do nothing
- The nearest-trader option is highlighted while it is off, with an explanation on hover, and options that do nothing without a trader are marked with a red "!"
- The trade log is also written to the game's log file
- Game messages follow the "Buyers and sellers talk" setting
- A trader stands still while a trade is going on

### Added: Fiefdom and other mods
- Fiefdom town merchants can be used as traders, with options to also use them, use them first, or use only them
- Player outposts can be picked as a town limit
- A warning about Fiefdom's town stock, with a "Don't show this again" box
- Trades with merchants are reported to Fiefdom, and money is kept per clan
- Other mods can mark their characters as traders and be told about each trade

### Changed
- A trader that can't pay, or has nothing to sell, is skipped until its money or stock changes, instead of for a few minutes
- A trader counts as able to pay when it can afford at least one item
- Characters waiting for a trader check again as soon as traders restock
- A closed chosen trader is checked once an hour
- A character no longer goes back to a trader it already left on the same trip
- After two trips in a row that sold or bought nothing, the character waits for a trader restock (at most one game day)
- Shorter option labels; the "look again every N hours" options were removed

### Fixed
- Characters walking back and forth forever between traders that couldn't pay
- "Only storages in the same town or outpost" found no storages in your own outposts, so overflow did nothing there

## 0.0.1 (2026-12-17)

First release.
