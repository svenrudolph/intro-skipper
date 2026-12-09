import type { Tab } from "../types.ts";
import { configForm } from "../components/config-form.ts";
import { configStore } from "../store/config-store.ts";

// Fork tab: the Riven path that analyzes .strm episodes just in time (docs/riven.md).
export const rivenTab: Tab = {
    id: "riven",
    label: "Riven (STRM)",
    render(container, signal) {
        const form = configForm(signal);
        const enabled = () => configStore.get("RivenEnabled") === true;

        container.append(
            form.field("RivenEnabled"),
            form.field("RivenLookahead", { visible: enabled }),
            form.field("RivenMaximumReadSeconds", { visible: enabled }),
            form.field("RivenReferenceWindowSeconds", { visible: enabled }),
            form.field("RivenMatchThreshold", { visible: enabled }),
            form.field("RivenMaximumBitDifferences", { visible: enabled }),
            form.field("RivenStopBufferSeconds", { visible: enabled }),
            form.field("RivenPremiumizeApiKey", { visible: enabled }),
            form.field("RivenFairUseThreshold", { visible: enabled }),
            form.field("RivenCreditsSeries", { visible: enabled }),
            form.field("RivenRemoveOtherIntroSegments", { visible: enabled }),
            form.field("RivenRetryMinutes", { visible: enabled }),
            form.field("RivenWriteRuntime", { visible: enabled }),
        );
    },
};
