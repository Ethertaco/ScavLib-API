# Contributing

[简体中文](CONTRIBUTING.zh.md)

You’re welcome to report issues, improve the code, or correct the documentation.

## Reporting a bug

When opening an issue, please include the following.

- Your game and SLA versions. If you use CCL or Together, include their versions too.
- The setup in which the issue occurred, such as SLA on its own, SLA with CCL, or Together multiplayer. For multiplayer issues, say whether the host or a client was affected.
- Steps to reproduce the issue, what you expected, and what happened.
- The relevant lines from `BepInEx/LogOutput.log`, along with any error stack trace.

## Making changes

Follow the [build instructions in the README](README.md#build) to set up your local environment. Write comments in English and describe how the code currently behaves.

For changes involving CCL or Together, use a separate test save to verify the relevant setup.

## Opening a pull request

- Explain what you changed and why.
- List the tests you ran and their results.
- If you change a public API, explain how mod authors should update their existing calls. Include a code example if you have one.
