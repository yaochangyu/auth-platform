/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { reactive } from 'vue';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { usePasswordReset } from '@/composables/usePasswordReset';
const form = reactive({
    email: '',
});
const { isSubmitting, error, forgotPasswordResult, forgotPassword } = usePasswordReset();
function onSubmit() {
    forgotPassword({ ...form });
}
const __VLS_ctx = {};
let __VLS_components;
let __VLS_intrinsics;
let __VLS_directives;
void __VLS_ctx, __VLS_components, __VLS_intrinsics, __VLS_directives;
void {};
void {};
void {};
void {};
void {};
void {};
void {};
const __VLS_dotValueBindings = () => ({
    forgotPasswordResult: {},
    form: {},
    error: {},
    isSubmitting: {},
});
const __VLS_template = () => {
    const { forgotPasswordResult, form, error, isSubmitting } = __VLS_dotValueBindings();
    if (!forgotPasswordResult.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.form, __VLS_intrinsics.form)({
            ...{ onSubmit: (onSubmit) },
            ...{ class: "space-y-4" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-4']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        let __VLS_0;
        /** @ts-ignore @type { | typeof Label | typeof Label} */
        Label;
        // @ts-ignore
        const __VLS_1 = __VLS_asFunctionalComponent1(__VLS_0, new {}({
            // @ts-ignore
            for: "email",
        }));
        const __VLS_2 = __VLS_1({
            for: "email",
        }, ...__VLS_functionalComponentArgsRest(__VLS_1));
        var __VLS_3;
        const { default: __VLS_5 } = __VLS_nonNull(__VLS_3.slots);
        // @ts-ignore
        [forgotPasswordResult,];
        let __VLS_6;
        /** @ts-ignore @type { | typeof Input} */
        Input;
        // @ts-ignore
        const __VLS_7 = __VLS_asFunctionalComponent1(__VLS_6, new {}({
            // @ts-ignore
            id: "email",
            // @ts-ignore
            modelValue: (form.value.email),
            // @ts-ignore
            type: "email",
            // @ts-ignore
            required: true,
        }));
        const __VLS_8 = __VLS_7({
            id: "email",
            modelValue: (form.value.email),
            type: "email",
            required: true,
        }, ...__VLS_functionalComponentArgsRest(__VLS_7));
        if (error.value) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.title);
        }
        let __VLS_11;
        /** @ts-ignore @type { | typeof Button | typeof Button} */
        Button;
        // @ts-ignore
        const __VLS_12 = __VLS_asFunctionalComponent1(__VLS_11, new {}({
            // @ts-ignore
            type: "submit",
            // @ts-ignore
            ...{ class: "w-full" },
            // @ts-ignore
            disabled: (isSubmitting.value),
        }));
        const __VLS_13 = __VLS_12({
            type: "submit",
            ...{ class: "w-full" },
            disabled: (isSubmitting.value),
        }, ...__VLS_functionalComponentArgsRest(__VLS_12));
        /** @type {__VLS_StyleScopedClasses['w-full']} */ ;
        var __VLS_14;
        const { default: __VLS_16 } = __VLS_nonNull(__VLS_14.slots);
        (isSubmitting.value ? '送出中...' : '寄送重設密碼信件');
        // @ts-ignore
        [form, error, error, isSubmitting, isSubmitting,];
        let __VLS_17;
        /** @ts-ignore @type { | typeof __VLS_components.RouterLink | typeof __VLS_components.RouterLink} */
        RouterLink;
        // @ts-ignore
        const __VLS_18 = __VLS_asFunctionalComponent1(__VLS_17, new {}({
            // @ts-ignore
            to: "/login",
            // @ts-ignore
            ...{ class: "block text-center text-sm text-muted-foreground hover:underline" },
        }));
        const __VLS_19 = __VLS_18({
            to: "/login",
            ...{ class: "block text-center text-sm text-muted-foreground hover:underline" },
        }, ...__VLS_functionalComponentArgsRest(__VLS_18));
        /** @type {__VLS_StyleScopedClasses['block']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-center']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
        /** @type {__VLS_StyleScopedClasses['hover:underline']} */ ;
        var __VLS_20;
        const { default: __VLS_22 } = __VLS_nonNull(__VLS_20.slots);
        // @ts-ignore
        [];
    }
    else {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-card-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
        (forgotPasswordResult.value.message);
    }
    // @ts-ignore
    [forgotPasswordResult,];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({});
export default {};
