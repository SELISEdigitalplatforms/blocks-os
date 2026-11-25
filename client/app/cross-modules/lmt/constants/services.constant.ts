import { tStatic } from "@seliseblocks/genesis-os";

const I18N_MODULE = "os.lmt";

/**
 * The Blocks services shown as cards on the LMT usage page and opened from there on the service-logs
 * page. `apiServiceNames` and `workerServiceName` are the `ServiceName` values the service writes its
 * logs and traces under (the first API name is also its log collection). Keep them in line with the
 * `blocks-services` key-value list that drives the logs and traces pages.
 *
 * OS is the merged app that replaced the separate os, logic, data, localization and monitor services.
 */
export const getServices = () =>
  [
    {
      label: "IAM",
      name: "iam",
      apiServiceNames: ["blocks-iam", "blocks-iam-api"],
      workerServiceName: "blocks-iam-worker",
    },
    {
      label: "OS",
      name: "os",
      apiServiceNames: ["blocks-os-net-react"],
      workerServiceName: "blocks-os-net-react-worker",
    },
    {
      label: tStatic(I18N_MODULE, "SERVICES_CONSTANT.UTILITIES"),
      name: "utilities",
      apiServiceNames: ["blocks-utilities", "blocks-utilities-api"],
      workerServiceName: "blocks-utilities-worker",
    },
    {
      label: tStatic(I18N_MODULE, "SERVICES_CONSTANT.RELEASE"),
      name: "release",
      apiServiceNames: ["blocks-release-api", "blocks-release"],
      workerServiceName: "blocks-release-worker",
    },
    {
      label: tStatic(I18N_MODULE, "SERVICES_CONSTANT.STUDIO"),
      name: "studio",
      apiServiceNames: ["blocks-studio", "blocks-studio-api"],
      workerServiceName: "blocks-studio-worker",
    },
    {
      label: tStatic(I18N_MODULE, "SERVICES_CONSTANT.AGENT"),
      name: "agent",
      apiServiceNames: ["selise-ai-api"],
      workerServiceName: "selise-ai-worker",
    },
  ] as const;
