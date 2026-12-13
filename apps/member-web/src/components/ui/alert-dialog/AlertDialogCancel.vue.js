/// <reference types="../../../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { reactiveOmit } from '@vueuse/core';
import { AlertDialogCancel } from 'reka-ui';
import { cn } from '@/lib/utils';
import { buttonVariants } from '@/components/ui/button';
const { defineProps, withDefaults, } = {};
const props = withDefaults(defineProps(), {
    variant: 'outline',
    size: 'default',
});
const delegatedProps = reactiveOmit(props, 'class', 'variant', 'size');
const __VLS_defaults = {
    variant: 'outline',
    size: 'default',
};
void __VLS_defaults;
const __VLS_ctx = {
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
    /** @ts-ignore @type { | typeof AlertDialogCancel | typeof AlertDialogCancel} */
    AlertDialogCancel;
    // @ts-ignore
    const __VLS_1 = __VLS_asFunctionalComponent1(__VLS_0, new {}({
        // @ts-ignore
        dataSlot: "alert-dialog-cancel",
        // @ts-ignore
        ...(__VLS_unwrap(delegatedProps, {})[0]),
        // @ts-ignore
        ...{ class: (__VLS_unwrap(cn, {})[0](
            // @ts-ignore
            '', 
            // @ts-ignore
            __VLS_unwrap(buttonVariants, {})[0]({ variant: __VLS_ctx.variant, size: __VLS_ctx.size }), 
            // @ts-ignore
            props.class)) },
    }));
    const __VLS_2 = __VLS_1({
        dataSlot: "alert-dialog-cancel",
        ...(__VLS_unwrap(delegatedProps, {})[0]),
        ...{ class: (__VLS_unwrap(cn, {})[0]('', __VLS_unwrap(buttonVariants, {})[0]({ variant: __VLS_ctx.variant, size: __VLS_ctx.size }), props.class)) },
    }, ...__VLS_functionalComponentArgsRest(__VLS_1));
    var __VLS_3;
    const { default: __VLS_5 } = __VLS_nonNull(__VLS_3.slots);
    var __VLS_6 = {};
    // @ts-ignore
    [delegatedProps, cn, buttonVariants, variant, size,];
    var __VLS_7 = __VLS_6;
    // @ts-ignore
    [];
    return {
        __VLS_Slots: {},
    };
};
void [__VLS_template, {}];
const __VLS_base = (await import('vue')).defineComponent({
    __typeProps: {},
    props: {},
});
const __VLS_export = {};
export default {};
