/// <reference types="../../../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { AlertDialogRoot, useForwardPropsEmits } from 'reka-ui';
const { defineProps, defineEmits, } = {};
const props = defineProps();
const emits = defineEmits();
const forwarded = useForwardPropsEmits(props, emits);
const __VLS_ctx = {
    ...{},
    ...{},
    ...{},
    ...{},
};
let __VLS_components;
let __VLS_intrinsics;
let __VLS_directives;
void __VLS_ctx, __VLS_components, __VLS_intrinsics, __VLS_directives;
const __VLS_template = () => {
    let __VLS_0;
    /** @ts-ignore @type { | typeof AlertDialogRoot | typeof AlertDialogRoot} */
    AlertDialogRoot;
    // @ts-ignore
    const __VLS_1 = __VLS_asFunctionalComponent1(__VLS_0, new {}({
        // @ts-ignore
        dataSlot: "alert-dialog",
        // @ts-ignore
        ...(__VLS_unwrap(forwarded, {})[0]),
    }));
    const __VLS_2 = __VLS_1({
        dataSlot: "alert-dialog",
        ...(__VLS_unwrap(forwarded, {})[0]),
    }, ...__VLS_functionalComponentArgsRest(__VLS_1));
    var __VLS_3;
    {
        const { default: __VLS_5 } = __VLS_nonNull(__VLS_3.slots);
        const [slotProps] = __VLS_vSlot(__VLS_nonNull(__VLS_5));
        var __VLS_6 = {
            ...(slotProps),
        };
        // @ts-ignore
        [forwarded,];
    }
    var __VLS_7 = __VLS_6;
    // @ts-ignore
    [];
    return {
        __VLS_Slots: {},
    };
};
void [__VLS_template, {}];
const __VLS_base = (await import('vue')).defineComponent({
    __typeEmits: {},
    __typeProps: {},
});
const __VLS_export = {};
export default {};
