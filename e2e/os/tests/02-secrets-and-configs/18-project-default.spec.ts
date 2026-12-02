import { test } from "../../../support/test-base";
import {
  addOutboundFixtureFlow,
  deleteProjectDefaultWithWarningFlow,
  inboundHasNoProjectDefaultItemFlow,
  openProjectDefaultPage,
  projectDefaultFixtureNames,
  recordPreviousProjectDefault,
  removeAsProjectDefaultFlow,
  restoreProjectDefaultState,
  setAsProjectDefaultFlow,
  setProjectDefaultInEditFormFlow,
  verifyEditCheckboxCheckedFlow,
  verifyNoProjectDefaultBannerFlow,
  verifyOnlyProjectDefaultAfterReloadFlow,
  verifyPlatformDefaultCardFlow,
} from "../../pages/secrets-and-configs/project-default";

/**
 * blocks-os-net-react#225 §10: the project default, set and removed from the ⋮ menu and the form, in
 * the shared `test` project (multi-org off there, D5/D15). The project default is held only for the
 * few seconds of this test; the seeded templates name the platform record explicitly, so system mail
 * is not rerouted. `afterAll` deletes the fixtures and puts the project's own project default back.
 */
test.describe.serial("Email project default (#225)", () => {
  const names = projectDefaultFixtureNames();
  let previous: string | undefined;

  test.afterAll(async ({ browser }, testInfo) => {
    await restoreProjectDefaultState(browser, testInfo, previous);
  });

  test("set, remove and set again from the menu and the form; inbound has no item; delete warns", async ({
    page,
  }) => {
    test.setTimeout(300_000);

    const api = await test.step("§10 step 1: open Secrets & Configs › Email", async () =>
      openProjectDefaultPage(page));

    await test.step("§10 step 2: record the current project default, if any", async () => {
      previous = await recordPreviousProjectDefault(page, api);
    });

    await test.step("§10 step 3: the seeded Default card is the PLATFORM DEFAULT and offers no project-default item (H5, C13)", async () => {
      await verifyPlatformDefaultCardFlow(page);
    });

    await test.step("§10 step 4: add the outbound Gmail fixture", async () => {
      await addOutboundFixtureFlow(page, names.outbound);
    });

    if (!previous) {
      await test.step("§10 step 5: without a project default the banner names the platform default (H13)", async () => {
        await verifyNoProjectDefaultBannerFlow(page);
      });
    }

    await test.step("§10 step 6: ⋮ › Set as project default shows the toast and the chip (H1)", async () => {
      await setAsProjectDefaultFlow(page, names.outbound);
    });

    await test.step("§10 step 7: after a reload only the fixture is the project default and the banner is gone (H2, H5)", async () => {
      await verifyOnlyProjectDefaultAfterReloadFlow(page, names.outbound);
    });

    await test.step("§10 step 8: Edit shows 'Use as project default' checked", async () => {
      await verifyEditCheckboxCheckedFlow(page, names.outbound);
    });

    await test.step("§10 step 9: ⋮ › Remove as project default shows the toast and removes the chip (H3)", async () => {
      await removeAsProjectDefaultFlow(page, names.outbound);
    });

    await test.step("§10 step 10: ticking 'Use as project default' in Edit brings the chip back (H4)", async () => {
      await setProjectDefaultInEditFormFlow(page, names.outbound);
    });

    await test.step("§10 step 11: an inbound configuration has no project-default item (C13)", async () => {
      await inboundHasNoProjectDefaultItemFlow(page, names.inbound);
    });

    await test.step("§10 step 12: deleting the project default warns, then removes the card (H14)", async () => {
      await deleteProjectDefaultWithWarningFlow(page, names.outbound);
    });
  });
});
