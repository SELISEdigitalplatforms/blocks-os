import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  type ISavePlatformBannerRequest,
  platformAdminService,
} from "@/pages/platform-admin/platform-admin.service";

export const PLATFORM_BANNERS_KEY = ["identifier", "platform-admin", "banners"] as const;

/** The banner list, in list order. */
export const usePlatformBanners = () =>
  useQuery({
    queryKey: [...PLATFORM_BANNERS_KEY, "list"],
    queryFn: () => platformAdminService.getBanners(),
    retry: false,
  });

/** One banner with every field, for the editor. */
export const usePlatformBanner = (id: string | undefined) =>
  useQuery({
    queryKey: [...PLATFORM_BANNERS_KEY, "one", id],
    queryFn: () => platformAdminService.getBanner(id!),
    enabled: Boolean(id),
    retry: false,
    // The editor keeps the admin's input; a background refetch must not replace the version it was based on.
    refetchOnWindowFocus: false,
    staleTime: Infinity,
  });

const useInvalidateBanners = () => {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: PLATFORM_BANNERS_KEY });
};

export const useSavePlatformBanner = () => {
  const invalidate = useInvalidateBanners();
  return useMutation({
    mutationFn: (request: ISavePlatformBannerRequest) => platformAdminService.saveBanner(request),
    onSettled: invalidate,
  });
};

/** The list's show switch: reads the banner, then saves it with the opposite on/off and the version read. */
export const useTogglePlatformBanner = () => {
  const invalidate = useInvalidateBanners();
  return useMutation({
    mutationFn: async (id: string) => {
      const { banner } = await platformAdminService.getBanner(id);
      return platformAdminService.saveBanner({
        id: banner.id,
        version: banner.version,
        name: banner.name,
        message: banner.message,
        type: banner.type,
        isClosable: banner.isClosable,
        allApps: banner.allApps,
        apps: banner.apps,
        startsAt: banner.startsAt ?? null,
        endsAt: banner.endsAt ?? null,
        isEnabled: !banner.isEnabled,
        details: banner.details ?? null,
      });
    },
    onSettled: invalidate,
  });
};

export const useDeletePlatformBanner = () => {
  const invalidate = useInvalidateBanners();
  return useMutation({
    mutationFn: (id: string) => platformAdminService.deleteBanner(id),
    onSettled: invalidate,
  });
};

export const useReorderPlatformBanners = () => {
  const invalidate = useInvalidateBanners();
  return useMutation({
    mutationFn: (ids: string[]) => platformAdminService.reorderBanners(ids),
    onSettled: invalidate,
  });
};
