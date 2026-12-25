# Authorship — what the human makes, and how Kettle keeps it

Written 2026-12-19 from a conversation with the user. [Goals.md](Goals.md) says what Kettle is for; this says which
files in a game hold the human touch, and how the engine and the agents should treat them. When a choice
about formats, folders, the editor or agent behaviour is unclear, choose the option that keeps the
authored layer small, readable and the creator's own.

## The split: authored vs derived

"Source code vs. boilerplate" is close, but the line runs elsewhere. The question for any file is:

> Delete it and ask an AI to regenerate it. Would a player notice, and care?

- **No → machinery.** The engine, the compat layer, build scripts, `.meta` GUIDs, serialisation noise,
  lock files, shader plumbing, caches, generated meshes. It can be regenerated, replaced or rewritten
  without changing the game.
- **Yes → authored.** The choices in it are the game.

The test cuts across file types. Some code is deeply creative: Bards' synths in `OnAudioFilterRead`, the
line-renderer limbs and horse legs, the rules of play. Some "creative" files are mostly machinery: a
`.prefab` is maybe 5% intent (this lamp, here, this warm) and 95% bookkeeping.

## Three layers

1. **Intent and taste.** What the game is, how it should feel, what it is *not*, and why a choice won.
   The most important layer, and today it mostly lives in the creator's head, not in files.
2. **Expression.** The concrete choices: tuning values, the shape of the world, dialogue, music, the
   look of the shaders, the rules in gameplay scripts, hand-placed things.
3. **Machinery.** Everything that turns layer 2 into pixels and sound. With agents it becomes cheap and
   malleable, which is the premise of Kettle.

## Where the human touch lives now

When an AI does the typing, the creator's work moves from making to **choosing and rejecting**.
"Rounder… a bit more… no, back" is the creative act. It's also the part that's lost today, because only
the final value is saved.

**Genericness hides in defaults.** Every value nobody chose on purpose is a place where the game feels
like every other game.

## How Kettle bakes it in

1. **Authored data is the source of truth; everything else is derived.** The terrain already works this
   way (`TerrainEditor.md`): the stroke layers are authored and the height map is computed from them.
   Apply the pattern everywhere. Save the intent ("a road from here to there"), let generators make the
   output, and never ask the creator to hand-edit something a generator could rebuild.
2. **The authored layer has its own home.** A project's game folder holds human decisions and little
   else. The engine is a dependency the creator never needs to open. Kettle's own formats (M11) drop
   the bookkeeping, so what remains in a scene or prefab file is the intent: readable, diffable, small.
3. **A creative brief agents read before every change.** One file per project (`brief.md`), like
   `CLAUDE.md` but for taste: what the game is, the mood, the palette, references, and what it is not.
   It keeps AI edits from drifting toward the average. `kettle new` creates an empty one with prompts.
4. **The "why" is saved with the edit.** Edits stick (goal 2); decisions should too. When a value is
   settled by talking, the short reason goes with it, so a later reader, human or agent, can tell a
   deliberate choice from an accident.
5. **Provenance on values.** Each authored value knows whether it is **human-set**, **AI-proposed and
   accepted**, or an **untouched default**. The command layer already records who made each edit
   (M12.1); this keeps that on the value. The editor can then show where no human has touched yet.
6. **Different rules for the two layers.** Agents may regenerate and refactor machinery freely. They
   change authored files only at the creator's direction, and reviews, diffs and the activity feed put
   the authored layer first.

In short: the files that matter are the ones that hold a choice. Kettle should keep the choice and the
reason for it, and make everything else cheap.
