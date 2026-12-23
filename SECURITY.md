# Security policy

## Supported versions

RedStrata has no stable release yet. Security fixes go into the newest version of the `main` branch only.

## Reporting a vulnerability

Please do not open a public issue, discussion or pull request for a security problem.

Report it privately through GitHub: open the [Security tab](https://github.com/RedScarf-Games/RedStrata/security) of this repository and choose **Report a vulnerability**. Only the maintainers can read the report, and we answer in it.

A good report says:

- which version or commit you used, and on which system
- what an attacker can do, and what they need for it
- how to reproduce it: steps, a small program, or the bytes or file that cause it

Please give us time to publish a fix before you make the problem public. We name you in the advisory if you want that.

## What we are most interested in

- Network input: the UDP transport, the handshake and encryption, and messages that crash a server or make it use too much memory
- Files from others: save files, asset paks, content packs, images, sounds and fonts
- The MCP server: access from another machine or from a web page, and world tools that do more than they say

Example games in `samples/` count too if the cause is in the engine.
