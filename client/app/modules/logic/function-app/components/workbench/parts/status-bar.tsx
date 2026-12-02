import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useStatusItems, type IStatusItem } from "@/modules/logic/function-app/components/workbench/extensions";

const Side = ({ items }: Readonly<{ items: readonly IStatusItem[] }>) => (
  <div className="wb-status-side">
    {items.map((item) => {
      const Item = item.component;
      return <Item key={item.id} />;
    })}
  </div>
);

/** The status bar: registered items on the left (live, draft, saved) and the right (cursor, language, theme, problems). */
export const StatusBar = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const items = useStatusItems();
  return (
    <footer className="wb-status" aria-label={t("WORKBENCH.STATUS_BAR")}>
      <Side items={items.filter((item) => item.side === "left")} />
      <Side items={items.filter((item) => item.side === "right")} />
    </footer>
  );
};
