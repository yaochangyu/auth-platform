/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { computed, reactive, watch } from 'vue';
import { useRoute } from 'vue-router';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { useAuth } from '@/composables/useAuth';
const form = reactive({
    email: '',
    password: '',
    confirmPassword: '',
    displayName: '',
});
const route = useRoute();
const returnUrl = computed(() => (typeof route.query.returnUrl === 'string' && route.query.returnUrl.length > 0 ? route.query.returnUrl : null));
const { isSubmitting, error, result, register } = useAuth();
watch(result, (value) => {
    if (value && returnUrl.value) {
        sessionStorage.setItem('member.pendingReturnUrl', returnUrl.value);
    }
});
function onSubmit() {
    register({ ...form });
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
    result: {},
    form: {},
    error: {},
    isSubmitting: {},
    returnUrl: {},
});
const __VLS_template = () => {
    const { result, form, error, isSubmitting, returnUrl } = __VLS_dotValueBindings();
    if (!result.value) {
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
        [result,];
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
        if (error.value?.errors?.email) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.errors.email[0]);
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
            for: "displayName",
        }));
        const __VLS_13 = __VLS_12({
            for: "displayName",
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
            id: "displayName",
            // @ts-ignore
            modelValue: (form.value.displayName),
            // @ts-ignore
            type: "text",
            // @ts-ignore
            required: true,
        }));
        const __VLS_19 = __VLS_18({
            id: "displayName",
            modelValue: (form.value.displayName),
            type: "text",
            required: true,
        }, ...__VLS_functionalComponentArgsRest(__VLS_18));
        if (error.value?.errors?.displayName) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.errors.displayName[0]);
        }
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        let __VLS_22;
        /** @ts-ignore @type { | typeof Label | typeof Label} */
        Label;
        // @ts-ignore
        const __VLS_23 = __VLS_asFunctionalComponent1(__VLS_22, new {}({
            // @ts-ignore
            for: "password",
        }));
        const __VLS_24 = __VLS_23({
            for: "password",
        }, ...__VLS_functionalComponentArgsRest(__VLS_23));
        var __VLS_25;
        const { default: __VLS_27 } = __VLS_nonNull(__VLS_25.slots);
        // @ts-ignore
        [form, error, error,];
        let __VLS_28;
        /** @ts-ignore @type { | typeof Input} */
        Input;
        // @ts-ignore
        const __VLS_29 = __VLS_asFunctionalComponent1(__VLS_28, new {}({
            // @ts-ignore
            id: "password",
            // @ts-ignore
            modelValue: (form.value.password),
            // @ts-ignore
            type: "password",
            // @ts-ignore
            required: true,
        }));
        const __VLS_30 = __VLS_29({
            id: "password",
            modelValue: (form.value.password),
            type: "password",
            required: true,
        }, ...__VLS_functionalComponentArgsRest(__VLS_29));
        if (error.value?.errors?.password) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-sm text-destructive" },
            });
            /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
            (error.value.errors.password[0]);
        }
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        let __VLS_33;
        /** @ts-ignore @type { | typeof Label | typeof Label} */
        Label;
        // @ts-ignore
        const __VLS_34 = __VLS_asFunctionalComponent1(__VLS_33, new {}({
            // @ts-ignore
            for: "confirmPassword",
        }));
        const __VLS_35 = __VLS_34({
            for: "confirmPassword",
        }, ...__VLS_functionalComponentArgsRest(__VLS_34));
        var __VLS_36;
        const { default: __VLS_38 } = __VLS_nonNull(__VLS_36.slots);
        // @ts-ignore
        [form, error, error,];
        let __VLS_39;
        /** @ts-ignore @type { | typeof Input} */
        Input;
        // @ts-ignore
        const __VLS_40 = __VLS_asFunctionalComponent1(__VLS_39, new {}({
            // @ts-ignore
            id: "confirmPassword",
            // @ts-ignore
            modelValue: (form.value.confirmPassword),
            // @ts-ignore
            type: "password",
            // @ts-ignore
            required: true,
        }));
        const __VLS_41 = __VLS_40({
            id: "confirmPassword",
            modelValue: (form.value.confirmPassword),
            type: "password",
            required: true,
        }, ...__VLS_functionalComponentArgsRest(__VLS_40));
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
        let __VLS_44;
        /** @ts-ignore @type { | typeof Button | typeof Button} */
        Button;
        // @ts-ignore
        const __VLS_45 = __VLS_asFunctionalComponent1(__VLS_44, new {}({
            // @ts-ignore
            type: "submit",
            // @ts-ignore
            ...{ class: "w-full" },
            // @ts-ignore
            disabled: (isSubmitting.value),
        }));
        const __VLS_46 = __VLS_45({
            type: "submit",
            ...{ class: "w-full" },
            disabled: (isSubmitting.value),
        }, ...__VLS_functionalComponentArgsRest(__VLS_45));
        /** @type {__VLS_StyleScopedClasses['w-full']} */ ;
        var __VLS_47;
        const { default: __VLS_49 } = __VLS_nonNull(__VLS_47.slots);
        (isSubmitting.value ? '送出中...' : '註冊');
        // @ts-ignore
        [form, error, error, error, error, error, isSubmitting, isSubmitting,];
    }
    else {
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-card-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
        (result.value.message);
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
        (result.value.status);
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "pt-2 text-sm" },
        });
        /** @type {__VLS_StyleScopedClasses['pt-2']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        let __VLS_50;
        /** @ts-ignore @type { | typeof __VLS_components.RouterLink | typeof __VLS_components.RouterLink} */
        RouterLink;
        // @ts-ignore
        const __VLS_51 = __VLS_asFunctionalComponent1(__VLS_50, new {}({
            // @ts-ignore
            to: (returnUrl.value ? { path: '/login', query: { returnUrl: returnUrl.value } } : '/login'),
            // @ts-ignore
            ...{ class: "text-primary hover:underline" },
        }));
        const __VLS_52 = __VLS_51({
            to: (returnUrl.value ? { path: '/login', query: { returnUrl: returnUrl.value } } : '/login'),
            ...{ class: "text-primary hover:underline" },
        }, ...__VLS_functionalComponentArgsRest(__VLS_51));
        /** @type {__VLS_StyleScopedClasses['text-primary']} */ ;
        /** @type {__VLS_StyleScopedClasses['hover:underline']} */ ;
        var __VLS_53;
        const { default: __VLS_55 } = __VLS_nonNull(__VLS_53.slots);
        // @ts-ignore
        [result, result, returnUrl, returnUrl,];
    }
    // @ts-ignore
    [];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({});
export default {};
