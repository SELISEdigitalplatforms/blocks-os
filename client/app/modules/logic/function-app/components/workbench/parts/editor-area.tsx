import { Fragment, useRef } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { EditorGroupView } from "@/modules/logic/function-app/components/workbench/parts/editor-group";
import { Sash } from "@/modules/logic/function-app/components/workbench/parts/sash";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { clampSplitRatio, DEFAULT_PREFS } from "@/modules/logic/function-app/components/workbench/state/prefs";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";

/** Flex share of a group: the remembered split, or all of the area when there is one group. */
const groupFlex = (split: boolean, index: number, ratio: number) => {
  if (!split) return "1 1 0";
  const share = index === 0 ? ratio : 1 - ratio;
  return `${share} 1 0`;
};

/** The editor groups side by side; with two, a sash between them sets their share (remembered per person). */
export const EditorArea = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const layout = useEditorStore((state) => state.layout);
  const splitRatio = useWorkbenchPrefs((state) => state.prefs.splitRatio);
  const update = useWorkbenchPrefs((state) => state.update);
  const area = useRef<HTMLDivElement>(null);
  const startRatio = useRef(splitRatio);
  const split = layout.groups.length > 1;

  const drag = (delta: number) => {
    const width = area.current?.getBoundingClientRect().width ?? 0;
    if (width <= 0) return;
    update({ splitRatio: clampSplitRatio(startRatio.current + delta / width, width) });
  };

  return (
    <div ref={area} className="wb-editors">
      {layout.groups.map((group, index) => (
        <Fragment key={group.id}>
          {index > 0 && (
            <Sash
              orientation="vertical"
              label={t("WORKBENCH.RESIZE_GROUPS")}
              onDragStart={() => {
                startRatio.current = splitRatio;
              }}
              onDrag={drag}
              onReset={() => update({ splitRatio: DEFAULT_PREFS.splitRatio })}
            />
          )}
          <EditorGroupView
            group={group}
            index={index}
            focused={index === layout.activeGroup}
            style={{ flex: groupFlex(split, index, splitRatio) }}
          />
        </Fragment>
      ))}
    </div>
  );
};
