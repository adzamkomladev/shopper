import { readTheme, subscribeTheme } from "@shopper/ui/hooks/theme";
import { ThemePicker } from "@shopper/ui/components/theme/menu";
import type { Theme } from "@shopper/ui/hooks/types";

/**
 * Figma "Application title bar". In Electron the window is frameless: this bar drags it and the OS
 * draws the window controls over its right edge. In a browser it is a plain header.
 */
export function TitleBar({ signedIn = false }: { signedIn?: boolean }) {
  return (
    <div className="app-drag flex min-h-10 shrink-0 items-center gap-3 border-b bg-card px-4 select-none">
      <span
        aria-hidden="true"
        className="grid size-6 place-items-center rounded-md bg-primary text-sm font-semibold text-primary-foreground"
      >
        S
      </span>
      <p className="text-sm font-semibold tracking-tight">Shopper App</p>
      {!signedIn && <ThemePicker touch />}
    </div>
  );
}

// Electron reads the page's theme-color to colour its window controls (apps/till/electron/src/main.ts).
const TITLE_BAR = { dark: "#0b1220", light: "#ffffff", system: "" } satisfies Record<Theme, string>;

/** Keeps Electron's window controls on the theme the cashier picked. Call once at start-up. */
export function followThemeInTitleBar() {
  const meta = document.head.appendChild(document.createElement("meta"));
  meta.name = "theme-color";
  const apply = (theme: Theme) => {
    meta.content = TITLE_BAR[theme];
  };
  apply(readTheme());
  subscribeTheme(apply);
}
