import { useSuspenseQuery } from "@tanstack/react-query";
import { OnlineCategories } from "../../../components/settings/online/categories";
import { OnlineOrdersCard } from "../../../components/settings/online/orders";
import { ResidencyCard } from "../../../components/settings/online/residency";
import { SettingsPage } from "../../../components/settings/page";
import { SETTINGS_COPY } from "../../../components/settings/states";
import { categoriesQuery } from "../../../queries/catalogue/list";
import { onlineSettingsQuery, useSaveOnlineOrders } from "../../../queries/settings/online";

/**
 * What the online store shows: on a box, whether it sells online at all and what leaves the building; everywhere,
 * which categories are listed. The switch and the box's forms share one save, so none overtakes another.
 */
export function OnlineSettingsScreen() {
  const settings = useSuspenseQuery(onlineSettingsQuery()).data;
  const categories = useSuspenseQuery(categoriesQuery()).data;
  const save = useSaveOnlineOrders();
  return (
    <SettingsPage {...SETTINGS_COPY.online}>
      {settings.box && <OnlineOrdersCard settings={settings} save={save} />}
      <OnlineCategories categories={categories} />
      {settings.residency && <ResidencyCard settings={settings} save={save} />}
    </SettingsPage>
  );
}
