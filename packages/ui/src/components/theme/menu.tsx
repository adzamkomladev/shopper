import { MonitorIcon, MoonIcon, SunIcon } from "lucide-react";
import { Button } from "#components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuTrigger,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
} from "#components/dropdown/menu";
import { setTheme, useTheme } from "#hooks/theme";
import type { Theme } from "#hooks/types";

const THEMES = [
  { value: "light", label: "Light", Icon: SunIcon },
  { value: "dark", label: "Dark", Icon: MoonIcon },
  { value: "system", label: "System", Icon: MonitorIcon },
] as const;

export function ThemePicker({ touch = false }: { touch?: boolean }) {
  const theme = useTheme();
  const Current = THEMES.find((item) => item.value === theme)!.Icon;
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button
          aria-label="Theme"
          title="Theme"
          size={touch ? "icon-touch" : "icon-lg"}
          variant="ghost"
          className="app-no-drag group bg-card text-card-foreground"
        >
          <Current
            aria-hidden
            className="motion-safe:transition-transform group-hover:motion-safe:rotate-12"
          />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" aria-label="Theme">
        <ThemeOptions theme={theme} />
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

/** The Theme submenu for a user menu: Light, Dark or System, saved per browser. */
export function ThemeMenu() {
  const theme = useTheme();
  const Current = THEMES.find((item) => item.value === theme)!.Icon;
  return (
    <DropdownMenuSub>
      <DropdownMenuSubTrigger>
        <Current />
        Theme
      </DropdownMenuSubTrigger>
      <DropdownMenuSubContent>
        <ThemeOptions theme={theme} />
      </DropdownMenuSubContent>
    </DropdownMenuSub>
  );
}

function ThemeOptions({ theme }: { theme: Theme }) {
  return (
    <DropdownMenuRadioGroup value={theme} onValueChange={(value) => setTheme(value as Theme)}>
      {THEMES.map((item) => (
        <DropdownMenuRadioItem key={item.value} value={item.value}>
          <item.Icon />
          {item.label}
        </DropdownMenuRadioItem>
      ))}
    </DropdownMenuRadioGroup>
  );
}
