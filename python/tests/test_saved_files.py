"""The end of a run: each saved file's full path, as a link a terminal can open (the C# app's SavedFilesTests)."""

from __future__ import annotations

import os
import sys

import pytest

from oventracker.commands.run import SAVED_FILES, _file_uri, saved_files_markup


@pytest.mark.skipif(sys.platform != "win32", reason="a Windows path")
def test_a_path_with_a_space_becomes_a_file_uri():
    assert _file_uri(r"C:\Users\Me\Documents\OvenTracker\2026-12-14 1706\report.md") == (
        "file:///C:/Users/Me/Documents/OvenTracker/2026-12-14%201706/report.md"
    )


def test_each_saved_file_is_on_a_line_of_its_own_with_its_full_path(tmp_path):
    folder = str(tmp_path / "2026-12-14 1706")
    lines = saved_files_markup(folder, links=False).split("\n")
    assert lines[0] == f"Saved to {os.path.abspath(folder)}:"
    assert [line.strip() for line in lines[1:]] == [os.path.join(os.path.abspath(folder), n) for n in SAVED_FILES]


def test_each_link_goes_to_its_file(tmp_path):
    folder = str(tmp_path / "2026-12-14 1706")
    text = saved_files_markup(folder, links=True)
    for name in SAVED_FILES:
        uri = _file_uri(os.path.join(folder, name))
        assert f"[link={uri}]" in text
        assert " " not in uri
