import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { captchaV3Service } from "../services/captcha-v3.service";

/** Under "captcha-config", so a change to today's configuration also reads v3 again. */
export const captchaV3QueryKey = (projectKey: string) => ["captcha-config", "v3", projectKey];

export const useGetCaptchaV3Config = (projectKey: string) =>
  useQuery({
    queryKey: captchaV3QueryKey(projectKey),
    queryFn: () => captchaV3Service.getCaptchaV3Config(),
    enabled: !!projectKey,
  });

export const useSaveCaptchaV3Config = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["captcha-config", "v3", "save"],
    mutationFn: captchaV3Service.saveCaptchaV3Config,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["captcha-config", "v3"] });
      // A save may create or rotate the linked secret: the Secrets list reads again.
      void queryClient.invalidateQueries({ queryKey: ["secrets", "list"] });
    },
  });
};

export const useDeleteCaptchaV3Config = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["captcha-config", "v3", "delete"],
    mutationFn: captchaV3Service.deleteCaptchaV3Config,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["captcha-config", "v3"] });
      void queryClient.invalidateQueries({ queryKey: ["secrets", "list"] });
    },
  });
};
