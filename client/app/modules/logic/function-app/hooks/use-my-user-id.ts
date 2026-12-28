import { useQuery } from "@tanstack/react-query";
import { externalClient } from "@/lib/http-client";

interface IamMe {
  itemId: string;
}

/**
 * The signed-in person's Blocks user id (the token's `user_id` claim, IAM `me` `itemId`); null until it is known.
 * Same query key and data as the console's other IAM `me` reads, so the answer is shared and fetched once.
 */
export const useMyUserId = (): string | null => {
  const { data } = useQuery({
    queryKey: ["iam", "me"],
    queryFn: async () => ((await externalClient("iam").get("/api/iam/me")) as { data: IamMe }).data,
    staleTime: Infinity,
  });
  return data?.itemId ?? null;
};
