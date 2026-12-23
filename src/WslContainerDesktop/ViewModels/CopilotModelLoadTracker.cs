// WSL Container Desktop - a WinUI 3 manager for WSL containers.
// Copyright (C) 2026 Michael Hacker
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace WslContainerDesktop.ViewModels;

internal sealed class CopilotModelLoadTracker
{
    private int _generation;

    internal bool IsBusy { get; private set; }

    internal int Begin(bool approved)
    {
        IsBusy = approved;
        return ++_generation;
    }

    internal bool IsCurrent(int generation) => generation == _generation;

    internal bool Complete(int generation)
    {
        if (!IsCurrent(generation)) return false;
        IsBusy = false;
        return true;
    }
}
