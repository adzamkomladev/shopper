---
name: pre-merge-review
description: Review Shopper changes before commit or PR using Claude Opus 5.5 at medium effort and a rules checklist. Use before every commit, PR, or when the user asks for a review.
---

# Pre-merge review

1. Run `vp check`, `vp run guard`, and `vp test --run`. Fix failures first; review a red build only
   if the user asks.
2. Follow `.agents/roles/reviewer.md` inline or use the reviewer role when delegation is allowed.
3. If any `.tsx`, CSS, or UI package changed, also follow the `ui-reviewer` role inline or delegate it when allowed. It runs the `ui-verify` loop
   with `playwright-cli` (Playwright MCP as fallback) and judges the result; a UI change without real
   screenshots at desktop, laptop, tablet, mobile and till sizes is not reviewed. If the caller
   (human or agent) cannot run a browser, say so and list what is unverified.
4. Fix every confirmed finding, rerun the checks, and rerun the review if the fixes were not trivial.
5. Report: the findings fixed, the findings rejected with reasons, and the final check results.

## Architecture cleanup rules

Follow current `layout.md` and `code-quality.md`: no hyphens in authored paths (explicit stable/framework/generated/published exceptions); backoffice screens/components/queries/stores/hooks have separate homes nested by context; schemas and exported reusable types have owning modules; workflow modules each implement one responsibility. Reuse `@shopper/utils` SHA-256 without changing domain hash contracts. Assets use `@shopper/assets` for policy/tracking/grants and Blobs for provider transport; browser bytes upload directly to R2/RustFS and are bounded/verified immediately before processing. Never add an API byte-upload fallback. Verify both storage adapters and preserve public routes/subpaths.
