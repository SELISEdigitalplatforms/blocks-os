import { useEffect } from "react";
import { useLocation, useNavigate, useParams } from "react-router";
import { useScopedPath, useT, tStatic } from "@seliseblocks/genesis-os";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { showErrorToast } from "@/hooks/use-toast";
import { ProxyForm } from "@/modules/logic/proxy/components/proxy-form";
import { useGetProxyById } from "@/modules/logic/proxy/hooks";

export const ProxyFormPage = ({ mode }: { mode: "create" | "edit" }) => {
  const { t } = useT("logic.proxy");
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { pathname } = useLocation();
  const params = useParams<{ proxyId?: string }>();
  const proxyId = params.proxyId;
  const isEdit = mode === "edit";
  const { data: proxy, isLoading, isFetched } = useGetProxyById(proxyId);

  useEffect(() => {
    if (isEdit && proxyId && isFetched && !isLoading && !proxy) {
      showErrorToast({ errors: tStatic("logic.proxy", "PROXY_FORM_PAGE.PROXY_NOT_FOUND") });
      navigate(scoped("proxy"));
    }
  }, [isEdit, isFetched, isLoading, navigate, proxy, proxyId, scoped]);

  // 2nd breadcrumb position: the proxy name instead of the raw id. Passed down, not written into the shared map.
  const breadcrumbTitles = isEdit
    ? {
        ...(proxy?.name ? { [pathname.replace(/\/edit$/, "")]: proxy.name } : {}),
        [pathname]: t("PROXY_FORM_PAGE.EDIT"),
      }
    : { [pathname]: t("PROXY_FORM_PAGE.NEW_PROXY") };

  const handleSuccess = (savedProxyId?: string) => {
    navigate(scoped(savedProxyId ? `proxy/${savedProxyId}` : "proxy"));
  };

  return (
    <div className="flex min-h-screen flex-col">
      <div className="flex-1 px-6 pb-8 pt-4">
        <ProxyForm
          mode={mode}
          proxy={proxy}
          isLoadingProxy={isEdit && isLoading}
          headerContent={<PageBreadcrumb breadcrumbIndex={3} customTitles={breadcrumbTitles} />}
          onSuccess={handleSuccess}
          onCancel={() => navigate(scoped(isEdit && proxyId ? `proxy/${proxyId}` : "proxy"))}
        />
      </div>
    </div>
  );
};
