import { Outlet } from "react-router";

/**
 * The monitor area's page frame: the frosted watercolor wall (`frost-backdrop`) behind every
 * monitor page, with the content centred at the console's reading width. Pages render plain
 * containers inside it -- this is the area's one `<main>` landmark -- and put their sections on
 * `frost-card` surfaces.
 */
export function MonitorLayout() {
  return (
    <main className="frost-backdrop min-h-full px-4 pb-14 pt-6 sm:px-7 sm:pt-8">
      <div className="mx-auto w-full max-w-[1520px]">
        <Outlet />
      </div>
    </main>
  );
}
