/// <reference types="../../../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { reactiveOmit } from '@vueuse/core';
import { AlertDialogContent, AlertDialogOverlay, AlertDialogPortal, useForwardPropsEmits, } from 'reka-ui';
import { cn } from '@/lib/utils';
const { defineProps, defineEmits, withDefaults, defineOptions, } = {};
defineOptions({
    inheritAttrs: false,
});
const props = withDefaults(defineProps(), {
    size: 'default',
});
const emits = defineEmits();
const delegatedProps = reactiveOmit(props, 'class', 'size');
const forwarded = useForwardPropsEmits(delegatedProps, emits);
const __VLS_defaults = {
    size: 'default',
};
void __VLS_defaults;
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
    /** @ts-ignore @type { | typeof AlertDialogPortal | typeof AlertDialogPortal} */
    AlertDialogPortal;
    // @ts-ignore
    const __VLS_1 = __VLS_asFunctionalComponent1(__VLS_0, new {}({}));
    const __VLS_2 = __VLS_1({}, ...__VLS_functionalComponentArgsRest(__VLS_1));
    var __VLS_3;
    const { default: __VLS_5 } = __VLS_nonNull(__VLS_3.slots);
    let __VLS_6;
    /** @ts-ignore @type { | typeof AlertDialogOverlay} */
    AlertDialogOverlay;
    // @ts-ignore
    const __VLS_7 = __VLS_asFunctionalComponent1(__VLS_6, new {}({
        // @ts-ignore
        dataSlot: "alert-dialog-overlay",
        // @ts-ignore
        ...{ class: "data-open:animate-in data-closed:animate-out data-closed:fade-out-0 data-open:fade-in-0 bg-black/10 duration-100 supports-backdrop-filter:backdrop-blur-xs fixed inset-0 z-50" },
    }));
    const __VLS_8 = __VLS_7({
        dataSlot: "alert-dialog-overlay",
        ...{ class: "data-open:animate-in data-closed:animate-out data-closed:fade-out-0 data-open:fade-in-0 bg-black/10 duration-100 supports-backdrop-filter:backdrop-blur-xs fixed inset-0 z-50" },
    }, ...__VLS_functionalComponentArgsRest(__VLS_7));
    /** @type {__VLS_StyleScopedClasses['data-open:animate-in']} */ ;
    /** @type {__VLS_StyleScopedClasses['data-closed:animate-out']} */ ;
    /** @type {__VLS_StyleScopedClasses['data-closed:fade-out-0']} */ ;
    /** @type {__VLS_StyleScopedClasses['data-open:fade-in-0']} */ ;
    /** @type {__VLS_StyleScopedClasses['bg-black/10']} */ ;
    /** @type {__VLS_StyleScopedClasses['duration-100']} */ ;
    /** @type {__VLS_StyleScopedClasses['supports-backdrop-filter:backdrop-blur-xs']} */ ;
    /** @type {__VLS_StyleScopedClasses['fixed']} */ ;
    /** @type {__VLS_StyleScopedClasses['inset-0']} */ ;
    /** @type {__VLS_StyleScopedClasses['z-50']} */ ;
    let __VLS_11;
    /** @ts-ignore @type { | typeof AlertDialogContent | typeof AlertDialogContent} */
    AlertDialogContent;
    // @ts-ignore
    const __VLS_12 = __VLS_asFunctionalComponent1(__VLS_11, new {}({
        // @ts-ignore
        dataSlot: "alert-dialog-content",
        // @ts-ignore
        dataSize: (__VLS_ctx.size),
        // @ts-ignore
        ...({ ...__VLS_ctx.$attrs, ...__VLS_unwrap(forwarded, {})[0] }),
        // @ts-ignore
        ...{ class: (
            // @ts-ignore
            __VLS_unwrap(cn, {})[0](
            // @ts-ignore
            'data-open:animate-in data-closed:animate-out data-closed:fade-out-0 data-open:fade-in-0 data-closed:zoom-out-95 data-open:zoom-in-95 bg-popover text-popover-foreground ring-foreground/10 gap-4 rounded-xl p-4 ring-1 duration-100 data-[size=default]:max-w-xs data-[size=sm]:max-w-xs data-[size=default]:sm:max-w-sm group/alert-dialog-content fixed top-1/2 left-1/2 z-50 grid w-full -translate-x-1/2 -translate-y-1/2 outline-none', 
            // @ts-ignore
            props.class)
            // @ts-ignore
            ) },
    }));
    const __VLS_13 = __VLS_12({
        dataSlot: "alert-dialog-content",
        dataSize: (__VLS_ctx.size),
        ...({ ...__VLS_ctx.$attrs, ...__VLS_unwrap(forwarded, {})[0] }),
        ...{ class: (__VLS_unwrap(cn, {})[0]('data-open:animate-in data-closed:animate-out data-closed:fade-out-0 data-open:fade-in-0 data-closed:zoom-out-95 data-open:zoom-in-95 bg-popover text-popover-foreground ring-foreground/10 gap-4 rounded-xl p-4 ring-1 duration-100 data-[size=default]:max-w-xs data-[size=sm]:max-w-xs data-[size=default]:sm:max-w-sm group/alert-dialog-content fixed top-1/2 left-1/2 z-50 grid w-full -translate-x-1/2 -translate-y-1/2 outline-none', props.class)) },
    }, ...__VLS_functionalComponentArgsRest(__VLS_12));
    var __VLS_14;
    const { default: __VLS_16 } = __VLS_nonNull(__VLS_14.slots);
    var __VLS_17 = {};
    // @ts-ignore
    [size, $attrs, forwarded, cn,];
    // @ts-ignore
    [];
    var __VLS_18 = __VLS_17;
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
    props: {},
});
const __VLS_export = {};
export default {};
