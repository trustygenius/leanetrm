"""Read the statements a pull request description makes under its headings."""

import re

# Markdown as GitHub renders it: fences and headings may be indented by up to
# three spaces; four make an indented code block.
FENCE = re.compile(r" {0,3}(`{3,}|~{3,})(.*)")
HEADING = re.compile(r" {0,3}(#{1,6})(?:[ \t]+(.*))?")
CLOSING_HASHES = re.compile(r"(?:^|[ \t]+)#+[ \t]*$")
COMMENT = re.compile(r"<!--.*?-->")
REASON = re.compile(
    r"^[ \t]*(?:>[ \t]*)*"  # block quotes
    r"(?:(?:[-*+]|\d{1,9}[.)])[ \t]+)?"  # a list item
    r"(?:\[[ xX]\][ \t]+)?"  # a task list box
    r"(?:Not applicable:|(?P<bold>\*\*|__|\*|_)Not applicable(?:(?P=bold):|:(?P=bold)))"
    r"[ \t]*\S",
    re.IGNORECASE | re.MULTILINE,
)


def rendered_lines(body: str) -> list[str]:
    """Return the body's lines with comments and fenced code blanked out.

    Neither is a statement in the rendered description: GitHub hides comments,
    an unclosed comment hides the rest of the body, and fenced code is shown as
    code until its closing fence or the end of the body.
    """
    lines: list[str] = []
    fence: tuple[str, int] | None = None
    in_comment = False
    for line in body.replace("\r\n", "\n").replace("\r", "\n").split("\n"):
        if fence is not None:
            closing = FENCE.fullmatch(line)
            if (
                closing
                and closing[1][0] == fence[0]
                and len(closing[1]) >= fence[1]
                and not closing[2].strip()
            ):
                fence = None
            lines.append("")
            continue
        if in_comment:
            end = line.find("-->")
            if end < 0:
                lines.append("")
                continue
            line, in_comment = line[end + 3 :], False
        elif (opening := FENCE.fullmatch(line)) and (
            # A backtick fence's info string cannot contain a backtick.
            opening[1][0] == "~" or "`" not in opening[2]
        ):
            fence = (opening[1][0], len(opening[1]))
            lines.append("")
            continue
        line = COMMENT.sub("", line)
        if (start := line.find("<!--")) >= 0:
            line, in_comment = line[:start], True
        lines.append(line)
    return lines


def sections(body: str, title: str) -> list[str]:
    """Return the rendered text under each heading of the body named ``title``.

    A section runs to the next heading of the same or a higher level, so its
    subheadings belong to it. Titles are compared without regard to case.
    """
    lines = rendered_lines(body)
    headings = [
        (index, len(heading[1]), CLOSING_HASHES.sub("", heading[2] or "").strip())
        for index, line in enumerate(lines)
        if (heading := HEADING.fullmatch(line))
    ]
    found = []
    for position, (start, level, name) in enumerate(headings):
        if name.casefold() != title.casefold():
            continue
        end = next(
            (index for index, later, _ in headings[position + 1 :] if later <= level),
            len(lines),
        )
        found.append("\n".join(lines[start + 1 : end]))
    return found
