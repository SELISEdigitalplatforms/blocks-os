import { expect, test } from "../../../support/test-base";
import {
  captureUsersListRequestsFlow,
  chooseUsersRowsPerPageFlow,
  ensureAtLeastUsersFlow,
  goToNextUsersPageFlow,
  openUsersWithQueryFlow,
  usersEmptyStateText,
  usersListResponseFlow,
  usersPageLabel,
  type UsersListResponse,
} from "../../pages/identity-and-access/users";
import type { Page } from "@playwright/test";

// #233 / #234 (spec §10): changing Rows per page on IAM › Users shows the first page at the
// new size. The fixture invites users into the run's own `test` project until it lists at
// least 11; globalTeardown deletes that project, so nothing needs cleaning up here.

const MIN_USERS = 11;
// QUESTIONS Q2: B (asifrafeen 7321003715): steps 2-5 sort by the unique email, because the
// default FirstName sort ties on invited users and IAM pages without a tie-breaker.
const SORT_BY_EMAIL = "?sort-property=Email";

/** §10 step 4: what must hold once the list settles after choosing 25. */
async function expectFirstPageAtSize25(
  page: Page,
  total: number,
  firstTenIds: string[],
  capture: ReturnType<typeof captureUsersListRequestsFlow>,
  settled: UsersListResponse,
) {
  // H4: the URL carries the new size and no later page.
  await expect(page).toHaveURL(/[?&]pageSize=25(&|$)/);
  expect(page.url()).not.toMatch(/[?&]page=[1-9]/);
  // H6: the sort stays as it was.
  expect(new URL(page.url()).searchParams.get("sort-property")).toBe("Email");
  // H7: all users up to 25, starting with the same users as page 1 at size 10.
  expect(settled.rows.length).toBe(Math.min(total, 25));
  expect(
    settled.rows.slice(0, 10).map((row) => row.itemId),
    "first ten ids at size 25 vs page 1 at size 10",
  ).toEqual(firstTenIds);
  await expect(page.getByRole("button", { name: settled.rows[0].email })).toBeVisible({
    timeout: 15_000,
  });
  await expect(usersEmptyStateText(page)).toBeHidden();
  // H1, C5, C9: once the list has settled, every users request since the choice asked for
  // page 0 at size 25 (so no wrong-page fetch happened in between).
  capture.stop();
  expect(capture.requests.length, "users list requests after choosing 25").toBeGreaterThan(0);
  for (const request of capture.requests) {
    expect(request, "users list request after choosing 25").toEqual({ page: 0, pageSize: 25 });
  }
  // H8: the bar is hidden when everything fits, as today; otherwise it reads page 1.
  if (total <= 25) {
    await expect(usersPageLabel(page)).toBeHidden();
  } else {
    await expect(page.getByText(`Page 1 of ${Math.ceil(total / 25)}`)).toBeVisible();
  }
}

test.describe("flows", () => {
  test("#233 H1 H2 H4 H7 H8 C1 C3 C5: Rows per page on IAM › Users returns to the first page", async ({
    page,
  }) => {
    test.setTimeout(420_000);

    let total = 0;
    await test.step("§10 step 1: the project lists at least 11 users", async () => {
      total = await ensureAtLeastUsersFlow(page, MIN_USERS, "rows233");
    });

    let firstTenIds: string[] = [];
    await test.step("§10 step 2: reference page 1 at size 10", async () => {
      const reference = await usersListResponseFlow(
        page,
        () => openUsersWithQueryFlow(page, SORT_BY_EMAIL),
        {
          page: 0,
          pageSize: 10,
        },
      );
      total = reference.totalCount;
      firstTenIds = reference.rows.map((row) => row.itemId);
      expect(firstTenIds).toHaveLength(10);
      await expect(page.getByText(`Page 1 of ${Math.ceil(total / 10)}`)).toBeVisible();
    });

    await test.step("§10 steps 3-4 (H1 H4 H7 H8 C5): choose 25 on page 1", async () => {
      const capture = captureUsersListRequestsFlow(page);
      const settled = await usersListResponseFlow(
        page,
        () => chooseUsersRowsPerPageFlow(page, 10, 25),
        { pageSize: 25 },
      );
      await expectFirstPageAtSize25(page, total, firstTenIds, capture, settled);
    });

    await test.step("§10 step 5 (H2 C3): choose 25 on page 2", async () => {
      await usersListResponseFlow(page, () => openUsersWithQueryFlow(page, SORT_BY_EMAIL), {
        page: 0,
        pageSize: 10,
      });
      // C3: Next changes only the page and keeps size 10.
      await usersListResponseFlow(page, () => goToNextUsersPageFlow(page), {
        page: 1,
        pageSize: 10,
      });
      await expect(page).toHaveURL(/[?&]page=1(&|$)/);

      const capture = captureUsersListRequestsFlow(page);
      const settled = await usersListResponseFlow(
        page,
        () => chooseUsersRowsPerPageFlow(page, 10, 25),
        { pageSize: 25 },
      );
      await expectFirstPageAtSize25(page, total, firstTenIds, capture, settled);
    });

    await test.step("§10 step 6 (C1, D3): a past-end URL is used as given", async () => {
      const pastEnd = Math.ceil(total / 50);
      const capture = captureUsersListRequestsFlow(page);
      await usersListResponseFlow(
        page,
        () => openUsersWithQueryFlow(page, `?page=${pastEnd}&pageSize=50`),
        {
          page: pastEnd,
          pageSize: 50,
        },
      );
      await expect(usersEmptyStateText(page)).toBeVisible({ timeout: 15_000 });
      // No automatic step back: give the page time to (wrongly) correct itself.
      await page.waitForTimeout(3_000);
      capture.stop();
      expect(new URL(page.url()).searchParams.get("page")).toBe(`${pastEnd}`);
      for (const request of capture.requests) {
        expect(request, "users list request for the past-end URL").toEqual({
          page: pastEnd,
          pageSize: 50,
        });
      }
    });
  });
});
