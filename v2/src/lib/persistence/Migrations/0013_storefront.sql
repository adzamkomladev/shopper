-- What a branch may still sell online: on hand less every hold still running, so a late release never keeps a unit off
-- sale. As in v1, a relay shop's figure is what its box last published, and orders that box has taken are already in it.
-- The store's listing and an order's hold both ask here, so they cannot disagree.
CREATE FUNCTION public.stock_available(shop uuid, site uuid, item uuid, moment timestamptz) RETURNS bigint
LANGUAGE sql STABLE AS $$
  SELECT (
    coalesce((SELECT sum(m.quantity_thousandths) FROM public.stock_movement m
      LEFT JOIN public.online_order o ON o.org_id = m.org_id AND o.id = m.order_id
      WHERE m.org_id = shop AND m.branch_id = site AND m.product_id = item AND o.relay_acked_at IS NULL), 0)
    + coalesce((SELECT a.quantity_thousandths FROM public.online_availability a
      WHERE a.org_id = shop AND a.branch_id = site AND a.product_id = item), 0)
    - coalesce((SELECT sum(h.quantity_thousandths) FROM public.stock_hold h
      WHERE h.org_id = shop AND h.branch_id = site AND h.product_id = item
        AND h.released_at IS NULL AND h.expires_at > moment), 0)
  )::bigint
$$;
