import { queryOptions, useMutation, useQueryClient } from "@tanstack/react-query";
import { licence } from "@shopper/core/schemas";
import { apiFetch } from "../../api/client";
import { currentShop } from "../../stores/shops";
import { offer, downloads, purchase } from "../../schemas/licence";

type Options = { extraTerminals: number; years: number };
export const licenceQuery = (options: Options = { extraTerminals: 0, years: 1 }) =>
  queryOptions({
    queryKey: ["licence", currentShop()?.id, options],
    queryFn: () =>
      apiFetch(
        `/billing/licence?extraTerminals=${options.extraTerminals}&years=${options.years}`,
        offer,
      ),
    refetchOnWindowFocus: "always",
    retry: false,
  });
export const downloadsQuery = (shop = currentShop()) =>
  queryOptions({
    queryKey: ["downloads", shop?.id],
    queryFn: () => apiFetch("/billing/downloads", downloads),
    retry: false,
  });
export function useBuy() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (body: Options) =>
      apiFetch("/billing/licence/purchases", purchase, { method: "POST", body }),
    onSuccess: (row) => {
      if (row.status === "open") window.location.assign(row.checkoutUrl);
      else void client.invalidateQueries({ queryKey: ["licence"] });
    },
  });
}
export function useActivate(id: string, move: boolean) {
  const client = useQueryClient();
  return useMutation({
    gcTime: 0,
    mutationFn: (request: string) =>
      apiFetch(
        move ? `/billing/licence/${id}/moves` : `/billing/licence/purchases/${id}/licence`,
        licence,
        {
          method: "POST",
          body: { request },
        },
      ),
    onSuccess: () => client.invalidateQueries({ queryKey: ["licence"] }),
  });
}
