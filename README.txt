Rent & Ruin 0.2.7
Needs the newest Meitou. Built and tested on 0.48.0.

RENT & RUIN - a code mod for Meitou (Kenshi)
============================================

Lease a town house instead of buying it. Miss the rent and the landlord gives you more time, then evicts you, then sends the
debt collectors.

Select a town house that is for sale: under "For sale:" the building panel now shows "To rent:" with a weekly price. Renting takes
a deposit and the first week, and the house becomes yours exactly as a bought one does (doors, locks, private) for as long as you
pay. Rent is paid from your money on the due day. If you cannot pay, you get 12 hours' grace, then a late fee and up to two
extensions; after that an eviction notice. When you are evicted the house goes back to its town, your people walk out, your
things go to the town's impound (buy them back within 14 days), the deposit pays what it can, and what is left becomes a debt.
Every week a crew of debt collectors comes for the tenant: they talk first. Pay all, or a fifth of it, and they leave. Refuse,
or have nothing, and they beat the tenant (and anyone who steps in) to a knock-out, never to death, take your money and what you
carry up to the debt, patch you up and leave: "Same time next week." Beat them and the next crew is bigger. Fail them often
enough and the debt becomes a bounty with the landlord's law.

The rent follows your mod list: a mod that makes houses dearer, or loot cheaper, changes the rent in step (both are read from
your data), and a rent that would take more than a quarter of your weekly income is lowered. Nothing is a list of known mods.


SETTINGS (Esc > Settings > Mods > Rent & Ruin)
----------------------------------------------
  Rent & Ruin                    On / Off. Off: no rent, no collectors, timers wait. (On)
  Rules                          Custom (the settings below), Relaxed (3 extensions, no collectors), Standard, Harsh (daily
                                 rent, no payment plan), Hardcore (collectors may kill). (Custom)
  Rent rhythm                    Weekly or Daily. Daily costs 15% more. (Weekly)
  Payback weeks                  8 to 104: weeks of rent that add up to the house's price. Higher = cheaper rent. (26)
  Economy adaptation             Off, Mod list, Mod list and my income. (Mod list and my income)
  Pay automatically              Rent is paid from your money on the due hour when you have it. (On)
  Extensions                     0 to 3 extra waits per late rent, 3 days each, 15% fee. (2)
  Debt collectors                Off: debts still grow and can be paid in the ledger, nobody comes. (On)
  Paying the share spares the beating
                                 Paying a fifth of the debt (to the collectors, or in the ledger before they come) sends them
                                 away. Off: only paying all of it. (On)
  Collectors may kill            Off: a beating never kills. On: no protection during a visit. (Off)
  After failed visits            Off, Bounty (the landlord's law takes the debt), Blacklist (they never rent to you again). (Bounty)
  Failed visits before that      1 to 10. (5)
  Rent holiday when a town falls No rent is due while the town is ruined or occupied. (On)
  Rent to own (% of rent)        0 to 100: this share of each payment counts toward the house; at its price it is yours. (0 = off)
  Loans                          The ledger offers loans from the Traders Guild, paid back like a debt. (On)
  Garnish earnings (%)           0 to 50: while you owe, this share of the money you take in each hour goes to the creditor.
                                 (0 = off)
  Rent line on buildings         "To rent:" on the building panel. (On)
  Rent line by the money         "Rent due in 2d", "Rent late: 1,015" or "Debt: 1,410" just above your money; click it for the
                                 ledger. (On)
  Ledger key                     Ctrl+R, Ctrl+Y or Off. (Ctrl+R)

Changes take effect at once. A price already agreed stays as it is until the next rent.


THE LEDGER (Ctrl+R, the line above the money, or F10 > "Rent & Ruin: open the ledger")
-------------------------------------------------------------------------------------
  Selected building   its rent, deposit and sale price, and RENT IT; for an inn, BOOK A WEEK (beds for your squad, a week for
                      five nights' price)
  Leases              PAY what is owed, MORE TIME (an extension), MOVE OUT (the deposit pays what you owe; the rest comes back)
  Debts               pay this week's SHARE or ALL
  Impound             GET THEM back (one of your people must be in that town)
  Loans               BORROW from the Traders Guild (10% fee, 5% a week)


GOOD TO KNOW
------------
- The rent price is fixed for each period: the house's sale price / payback weeks, times the town (a village 0.85, an outpost
  0.75), your standing with its owners (good relations and a long record of paying on time make it cheaper; past evictions raise
  the deposit), and the economy factor. Hostile factions do not rent to you, and ruins are not rented.
- Interest on a debt is 5% a week and never takes it above double what it was.
- The collectors are their own neutral faction, so a fight with them never pulls a town's guards in. Beating them adds a 25%
  collection fee and makes the landlord like you less; killing one makes them like you a lot less.
- "Never killed": during a visit the collectors' hits on the people they beat count as blunt (no cuts, no bleeding) and cannot
  destroy a limb; deaths, lost limbs and lost heads are refused from the start of the visit until 6 game hours after it.
  "Collectors may kill" turns all of that off.
- Everything is saved in your save game. A save made during a collectors' visit calls the visit off when loaded (they come back
  the next day).
- Importing a save (Import game) brings your leases, debts, impounded things and tenant records along. With "Import Buildings"
  ticked a leased house stays yours and its lease goes on: rent is due as before. Without it the house is its town's again: the
  lease ends and the deposit comes back, less anything you owed. A game imported with Rent & Ruin 0.2.0 or older lost its leases
  (the houses stayed yours, free): import the original save again to get them back.
- A house you move out of, or are evicted from, while its town is not in the world (far away, or just after loading or
  importing) goes back to the town when the town is there again. The lease ends at once.
- Furniture you built in a leased house stays in the house after an eviction, empty: its contents go to the impound.
- With the Recap mod (1.2 or later), renting a house, an eviction, a house paid off, a debt paid off and each collectors' visit
  that ends in a fight become moments in its recap. Without Recap nothing changes.
- Removing the mod: leased houses stay yours, free, and debts are gone.
- Bank Use! (a banking mod) keeps no account: its deposits take cats from your purse (for better relations) and its withdrawals
  give cats (for worse ones). Auto-pay, like everything in Rent & Ruin, uses your purse.


REQUIREMENTS AND INSTALL
------------------------
Needs the newest Meitou: 0.48.0 or newer (built and tested on Meitou 0.48.0). Put the RentAndRuin folder in Kenshi\mods and
enable "RentAndRuin.mod" in the Meitou launcher (it holds the debt collectors' records; code mods go last in the list). Without
the .mod enabled, rent and debts still work but no collectors come.


VERSION HISTORY
---------------
  0.2.7  Made for Meitou 0.48.0. A house goes back to its town again after an eviction or Move out (newer versions of the game
         changed the call for it, so the house stayed yours).
  0.2.6  The ledger now draws its panels and buttons in Meitou UI mode.
  0.2.5  For Meitou 0.29.0 and newer. A week booked at an inn is paid once again: 0.29.0 keeps paid beds per faction, and
         0.2.4 booked them under the wrong one, so each night of the week was charged again (or "Can't afford").
  0.2.4  For Meitou 0.28.2 and newer. When the game does not open the collectors' demand talk by itself, the mod opens it
         again (0.28.2 keeps a conversation for each player seat, and the mod's backup could no longer find the game's call).
  0.2.2  Rent, leases and inn bookings have dedicated building buttons. Quotes appear while paused.
  0.2.1  For Meitou 0.27.0 and newer. Importing a save keeps your leases, debts and impounded things: before, the rented houses
         stayed yours but the leases were forgotten, so no rent was billed and Move out was gone (Meitou's import leaves every mod's
         saved data behind; the mod now reads its own from the save you import). A leased house the import does not bring along
         ends its lease and returns the deposit. Moving out of, or being evicted from, a house whose town is not in the world now
         gives it back when the town is there (it used to stay yours).
  0.2.0  For Meitou 0.23.1 and newer only. When the game does not open the collectors' demand talk by itself, the mod opens it
         again (on 0.23.1 that backup no longer found the game's call, so the beating started without the talk). Leases, debts,
         the impound and settings carry over.
  0.1.3  Debt collectors work on Meitou 0.22.2-nightly.20261123 (a visit stopped with an error there).
  0.1.2  A collectors' visit no longer breaks when the collectors are beaten (Meitou 0.21 and later).
  0.1.1  Display fixes: one BORROW button when the loan offer is 1,000 or less, the whole rent on the building panel, a late
         lease's state on its own line in the ledger.
  0.1.0  First release.
