"""What each colour means, the same on every screen (Ui/Theme.cs). Bake is orange and convection purple; cyan is
something to press or type; green, yellow and red are good, take care and bad; grey is background. Colour only ever
repeats what the words say, so nothing is lost without it (NO_COLOR, a file, or eyes that don't tell them apart).

The styles ``bake``, ``convection`` and ``key`` are in the console's theme (console.py)."""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Any, Iterable, Sequence

from ..ovens import OvenProfile
from ..units import OvenMode, mode_name
from .console import escape
from .widgets import grid, markup, rows

_VERDICTS = {"Accurate": "green", "Borderline": "yellow", "Out of tolerance": "red"}


def color_of(mode: OvenMode) -> str:
    """The mode's colour, for markup, borders and large text."""
    return "orange1" if mode == OvenMode.Bake else "mediumpurple1"


def mode_text(mode: OvenMode, text: str | None = None) -> str:
    """Theme.Mode: text about one mode (its name, unless given), in its colour. Plain text in, markup out."""
    return f"[{mode.name.lower()}]{escape(text if text is not None else mode_name(mode))}[/]"


def mode_style(name: str) -> str:
    """The style of a table cell that holds a mode's name: that mode's, or bold for any other text."""
    return next((m.name.lower() for m in (OvenMode.Bake, OvenMode.Convection) if name == mode_name(m)), "bold")


def key(k: str) -> str:
    """A key to press."""
    return f"[key]{escape(k)}[/]"


def verdicts(text: str) -> str:
    """Text with any verdict in it in the verdict's colour. Plain text in, markup out."""
    return re.sub("|".join(_VERDICTS), lambda m: f"[{_VERDICTS[m.group()]}]{m.group()}[/]", escape(text))


def pair_grid(lines: Iterable[tuple[str, str]]) -> Any:
    """Two columns of markup: a label or mark, and its text, which wraps under itself."""
    g = grid(no_wrap_first=True)
    for mark, text in lines:
        g.add_row(markup(mark), markup(text))
    return g


@dataclass(frozen=True)
class StepList:
    """An oven's steps for doing something, from its profile: a title, then one numbered line each."""

    title: str
    steps: Sequence[str]

    @staticmethod
    def of(oven: OvenProfile, steps: Sequence[str] | None, title: str) -> StepList | None:
        """The steps, or None when the profile has none or stands for every oven."""
        return StepList(title, steps) if steps and not oven.is_generic else None

    def render(self) -> Any:
        return rows(markup(f"[bold]{escape(self.title)}[/]"), pair_grid((f"[orange1]{i + 1}.[/]", escape(s)) for i, s in enumerate(self.steps)))
