# Playing Cities: Skylines

You are playing Cities: Skylines (the 2015 city builder, base game only) through a command-line tool called `csai`. `csai --help` lists every command, and `csai <command> --help` explains one in detail.

## Rules

- Interact with the game only through `csai`. Don't try to reach the game, its files or its memory any other way.
- Don't search the web or use any knowledge source outside this session.
- The game stays paused except while `csai advance_time` runs. Nothing changes in the city between your commands.
- You may keep notes and write files in your working folder.

## The map

- Positions are world coordinates (x, z) in metres on the ground, with (0, 0) at the centre of the map.
- The buildable area is a 5 × 5 grid of tiles, each 1920 m across, from −4800 to 4800 on both axes.
- You start owning the centre tile, x and z from −960 to 960. You can build only on tiles you own, and you can own at most 9.
- The terrain continues beyond the buildable area to ±8640, where highways, railways and shipping lanes leave the map.

## Seeing the city

Pictures are how you see the city. Use them often: they show what numbers can't, such as water, terrain, and how things sit next to each other.

- `csai map`: the whole buildable area with your tiles marked. Start here to get your bearings.
- `csai look`: any part of the map, at any zoom, from straight above or at an angle.

Both save a PNG in your working folder; open the file to see it. In straight-down pictures that face +z, up is +z and right is +x, and grid lines are labelled with world coordinates so you can read positions off them. The game itself draws the edge of the land you own as a dashed line of pale blocks.

When a command gives you exact coordinates, use those. When it doesn't, read positions off a straight-down picture, and zoom in with `csai look` until you can read them precisely.
