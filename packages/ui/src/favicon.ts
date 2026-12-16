const mark = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32">
  <rect width="32" height="32" rx="6" fill="oklch(39.81% 0.0598 208.13)"/>
  <path d="M22 11c0-6-12-6-12 0s12 3 12 10-12 6-12 0" fill="none" stroke="white" stroke-width="3.5"/>
</svg>`;

export const favicon = {
  rel: "icon",
  type: "image/svg+xml",
  href: `data:image/svg+xml,${encodeURIComponent(mark)}`,
} as const;
