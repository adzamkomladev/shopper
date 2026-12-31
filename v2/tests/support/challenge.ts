import type { Page } from '@playwright/test'

export async function completeChallenge(page: Page) {
  await page.route('https://challenges.cloudflare.com/turnstile/v0/api.js*', (route) =>
    route.fulfill({
      contentType: 'text/javascript',
      body: `window.turnstile = {
      render(node, options) {
        node.textContent = 'Check complete'
        node.dataset.check = String(this.checks = (this.checks || 0) + 1)
        options.callback('passed-' + options.action)
        return 'local-check'
      }, remove() {}
    }`,
    }),
  )
}
