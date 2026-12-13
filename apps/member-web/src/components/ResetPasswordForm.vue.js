/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { reactive } from 'vue';
import { useRoute } from 'vue-router';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { usePasswordReset } from '@/composables/usePasswordReset';
const route = useRoute();
const form = reactive({
    newPassword: '',
    confirmPassword: '',
});
const { isSubmitting, error, resetPasswordResult, resetPassword } = usePasswordReset();
function onSubmit() {
    const verificationToken = typeof route.query.token === 'string' ? route.query.token : '';
    resetPassword({ verificationToken, ...form });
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
void {};
void {};
void {};
void {};
void {};
void {};
const __VLS_dotValueBindings = () => ({
    resetPasswordResult: {},
    form: {},
    error: {},
    isSubmitting: {},
});
const __VLS_template = () => {
    const { resetPasswordResult, form, error, isSubmitting } = __VLS_dotValueBindings();
    if (!resetPasswordResult.value) {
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
            for: "newPassword",
        }));
        const __VLS_2 = __VLS_1({
            for: "newPassword",
        }, ...__VLS_functionalComponentArgsRest(__VLS_1));
        var __VLS_3;
        const { default: __VLS_5 } = __VLS_nonNull(__VLS_3.slots);
        // @ts-ignore
        [resetPasswordResult,];
        let __VLS_6;
        /** @ts-ignore @type { | typeof Input} */
        Input;
        // @ts-ignore
        const __VLS_7 = __VLS_asFunctionalComponent1(__VLS_6, new {}({
            // @ts-ignore
            id: "newPassword",
            // @ts-ignore
            modelValue: (form.value.newPassword),
            // @ts-ignore
            type: "password",
            // @ts-ignore
            required: true,
        }));
        const __VLS_8 = __VLS_7({
            id: "newPassword",
            modelValue: (form.value.newPassword),
            type: "password",
            required: true,
        }, ...__VLS_functionalComponentArgsRest(__VLS_7));
        if (error.value?.errors?.newPassword) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.errors.newPassword[0]);
        }
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        let __VLS_11;
        /** @ts-ignore @type { | typeof Label | typeof Label} */
        Label;
        // @ts-ignore
        const __VLS_12 = __VLS_asFunctionalComponent1(__VLS_11, new {}({
            // @ts-ignore
            for: "confirmPassword",
        }));
        const __VLS_13 = __VLS_12({
            for: "confirmPassword",
        }, ...__VLS_functionalComponentArgsRest(__VLS_12));
        var __VLS_14;
        const { default: __VLS_16 } = __VLS_nonNull(__VLS_14.slots);
        // @ts-ignore
        [form, error, error,];
        let __VLS_17;
        /** @ts-ignore @type { | typeof Input} */
        Input;
        // @ts-ignore
        const __VLS_18 = __VLS_asFunctionalComponent1(__VLS_17, new {}({
            // @ts-ignore
            id: "confirmPassword",
            // @ts-ignore
            modelValue: (form.value.confirmPassword),
            // @ts-ignore
            type: "password",
            // @ts-ignore
            required: true,
        }));
        const __VLS_19 = __VLS_18({
            id: "confirmPassword",
            modelValue: (form.value.confirmPassword),
            type: "password",
            required: true,
        }, ...__VLS_functionalComponentArgsRest(__VLS_18));
        if (error.value?.errors?.confirmPassword) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.errors.confirmPassword[0]);
        }
        if (error.value && !error.value.errors) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.title);
        }
        let __VLS_22;
        /** @ts-ignore @type { | typeof Button | typeof Button} */
        Button;
        // @ts-ignore
        const __VLS_23 = __VLS_asFunctionalComponent1(__VLS_22, new {}({
            // @ts-ignore
            type: "submit",
            // @ts-ignore
            ...{ class: "w-full" },
            // @ts-ignore
            disabled: (isSubmitting.value),
        }));
        const __VLS_24 = __VLS_23({
            type: "submit",
            ...{ class: "w-full" },
            disabled: (isSubmitting.value),
        }, ...__VLS_functionalComponentArgsRest(__VLS_23));
        /** @type {__VLS_StyleScopedClasses['w-full']} */ ;
        var __VLS_25;
        const { default: __VLS_27 } = __VLS_nonNull(__VLS_25.slots);
        (isSubmitting.value ? '送出中...' : '重設密碼');
        // @ts-ignore
        [form, error, error, error, error, error, isSubmitting, isSubmitting,];
    }
    else {
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "space-y-4" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-4']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-card-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
        (resetPasswordResult.value.message);
        let __VLS_28;
        /** @ts-ignore @type { | typeof __VLS_components.RouterLink | typeof __VLS_components.RouterLink} */
        RouterLink;
        // @ts-ignore
        const __VLS_29 = __VLS_asFunctionalComponent1(__VLS_28, new {}({
            // @ts-ignore
            to: "/login",
            // @ts-ignore
            ...{ class: "block text-center text-sm text-muted-foreground hover:underline" },
        }));
        const __VLS_30 = __VLS_29({
            to: "/login",
            ...{ class: "block text-center text-sm text-muted-foreground hover:underline" },
        }, ...__VLS_functionalComponentArgsRest(__VLS_29));
        /** @type {__VLS_StyleScopedClasses['block']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-center']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
        /** @type {__VLS_StyleScopedClasses['hover:underline']} */ ;
        var __VLS_31;
        const { default: __VLS_33 } = __VLS_nonNull(__VLS_31.slots);
        // @ts-ignore
        [resetPasswordResult,];
    }
    // @ts-ignore
    [];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({});
export default {};
