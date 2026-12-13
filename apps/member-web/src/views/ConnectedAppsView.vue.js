/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { onMounted } from 'vue';
import { AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger, } from '@/components/ui/alert-dialog';
import { Button } from '@/components/ui/button';
import { useConnectedApps } from '@/composables/useConnectedApps';
const { isLoading, isRevoking, error, apps, fetchApps, revokeApp } = useConnectedApps();
onMounted(fetchApps);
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
const __VLS_dotValueBindings = () => ({
    error: {},
    isLoading: {},
    apps: {},
});
const __VLS_template = () => {
    const { error, isLoading, apps } = __VLS_dotValueBindings();
    __VLS_asFunctionalElement1(__VLS_intrinsics.main, __VLS_intrinsics.main)({
        ...{ class: "flex min-h-screen items-center justify-center bg-background px-4 py-8" },
    });
    /** @type {__VLS_StyleScopedClasses['flex']} */ ;
    /** @type {__VLS_StyleScopedClasses['min-h-screen']} */ ;
    /** @type {__VLS_StyleScopedClasses['items-center']} */ ;
    /** @type {__VLS_StyleScopedClasses['justify-center']} */ ;
    /** @type {__VLS_StyleScopedClasses['bg-background']} */ ;
    /** @type {__VLS_StyleScopedClasses['px-4']} */ ;
    /** @type {__VLS_StyleScopedClasses['py-8']} */ ;
    __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
        ...{ class: "w-full max-w-md space-y-6 rounded-lg border bg-card p-8 shadow-sm" },
    });
    /** @type {__VLS_StyleScopedClasses['w-full']} */ ;
    /** @type {__VLS_StyleScopedClasses['max-w-md']} */ ;
    /** @type {__VLS_StyleScopedClasses['space-y-6']} */ ;
    /** @type {__VLS_StyleScopedClasses['rounded-lg']} */ ;
    /** @type {__VLS_StyleScopedClasses['border']} */ ;
    /** @type {__VLS_StyleScopedClasses['bg-card']} */ ;
    /** @type {__VLS_StyleScopedClasses['p-8']} */ ;
    /** @type {__VLS_StyleScopedClasses['shadow-sm']} */ ;
    __VLS_asFunctionalElement1(__VLS_intrinsics.h1, __VLS_intrinsics.h1)({
        ...{ class: "text-2xl font-semibold text-card-foreground" },
    });
    /** @type {__VLS_StyleScopedClasses['text-2xl']} */ ;
    /** @type {__VLS_StyleScopedClasses['font-semibold']} */ ;
    /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
    if (error.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-destructive" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
        (error.value.title);
    }
    if (isLoading.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
    }
    else if (apps.value.length === 0) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
    }
    else {
        __VLS_asFunctionalElement1(__VLS_intrinsics.ul, __VLS_intrinsics.ul)({
            ...{ class: "space-y-3" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-3']} */ ;
        const __VLS_0 = __VLS_tryAsConstant((apps.value));
        for (const [app] of __VLS_vFor(__VLS_nonNull(__VLS_0))) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.li, __VLS_intrinsics.li)({
                key: (app.appId),
                ...{ class: "flex items-center justify-between rounded-md border p-3" },
            });
            /** @type {__VLS_StyleScopedClasses['flex']} */ ;
            /** @type {__VLS_StyleScopedClasses['items-center']} */ ;
            /** @type {__VLS_StyleScopedClasses['justify-between']} */ ;
            /** @type {__VLS_StyleScopedClasses['rounded-md']} */ ;
            /** @type {__VLS_StyleScopedClasses['border']} */ ;
            /** @type {__VLS_StyleScopedClasses['p-3']} */ ;
            __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({});
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "font-medium text-card-foreground" },
            });
            /** @type {__VLS_StyleScopedClasses['font-medium']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
            (app.appName);
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
                ...{ class: "text-xs text-muted-foreground" },
            });
            /** @type {__VLS_StyleScopedClasses['text-xs']} */ ;
            /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
            (new Date(app.authorizedAt).toLocaleString());
            let __VLS_1;
            /** @ts-ignore @type { | typeof AlertDialog | typeof AlertDialog} */
            AlertDialog;
            // @ts-ignore
            const __VLS_2 = __VLS_asFunctionalComponent1(__VLS_1, new {}({}));
            const __VLS_3 = __VLS_2({}, ...__VLS_functionalComponentArgsRest(__VLS_2));
            var __VLS_4;
            const { default: __VLS_6 } = __VLS_nonNull(__VLS_4.slots);
            let __VLS_7;
            /** @ts-ignore @type { | typeof AlertDialogTrigger | typeof AlertDialogTrigger} */
            AlertDialogTrigger;
            // @ts-ignore
            const __VLS_8 = __VLS_asFunctionalComponent1(__VLS_7, new {}({
                // @ts-ignore
                asChild: true,
            }));
            const __VLS_9 = __VLS_8({
                asChild: true,
            }, ...__VLS_functionalComponentArgsRest(__VLS_8));
            var __VLS_10;
            const { default: __VLS_12 } = __VLS_nonNull(__VLS_10.slots);
            let __VLS_13;
            /** @ts-ignore @type { | typeof Button | typeof Button} */
            Button;
            // @ts-ignore
            const __VLS_14 = __VLS_asFunctionalComponent1(__VLS_13, new {}({
                // @ts-ignore
                variant: "outline",
                // @ts-ignore
                size: "sm",
                // @ts-ignore
                disabled: (__VLS_unwrap(isRevoking, {})[0]),
            }));
            const __VLS_15 = __VLS_14({
                variant: "outline",
                size: "sm",
                disabled: (__VLS_unwrap(isRevoking, {})[0]),
            }, ...__VLS_functionalComponentArgsRest(__VLS_14));
            var __VLS_16;
            const { default: __VLS_18 } = __VLS_nonNull(__VLS_16.slots);
            // @ts-ignore
            [error, error, isLoading, apps, apps, isRevoking,];
            // @ts-ignore
            [];
            let __VLS_19;
            /** @ts-ignore @type { | typeof AlertDialogContent | typeof AlertDialogContent} */
            AlertDialogContent;
            // @ts-ignore
            const __VLS_20 = __VLS_asFunctionalComponent1(__VLS_19, new {}({}));
            const __VLS_21 = __VLS_20({}, ...__VLS_functionalComponentArgsRest(__VLS_20));
            var __VLS_22;
            const { default: __VLS_24 } = __VLS_nonNull(__VLS_22.slots);
            let __VLS_25;
            /** @ts-ignore @type { | typeof AlertDialogHeader | typeof AlertDialogHeader} */
            AlertDialogHeader;
            // @ts-ignore
            const __VLS_26 = __VLS_asFunctionalComponent1(__VLS_25, new {}({}));
            const __VLS_27 = __VLS_26({}, ...__VLS_functionalComponentArgsRest(__VLS_26));
            var __VLS_28;
            const { default: __VLS_30 } = __VLS_nonNull(__VLS_28.slots);
            let __VLS_31;
            /** @ts-ignore @type { | typeof AlertDialogTitle | typeof AlertDialogTitle} */
            AlertDialogTitle;
            // @ts-ignore
            const __VLS_32 = __VLS_asFunctionalComponent1(__VLS_31, new {}({}));
            const __VLS_33 = __VLS_32({}, ...__VLS_functionalComponentArgsRest(__VLS_32));
            var __VLS_34;
            const { default: __VLS_36 } = __VLS_nonNull(__VLS_34.slots);
            (app.appName);
            // @ts-ignore
            [];
            let __VLS_37;
            /** @ts-ignore @type { | typeof AlertDialogDescription | typeof AlertDialogDescription} */
            AlertDialogDescription;
            // @ts-ignore
            const __VLS_38 = __VLS_asFunctionalComponent1(__VLS_37, new {}({}));
            const __VLS_39 = __VLS_38({}, ...__VLS_functionalComponentArgsRest(__VLS_38));
            var __VLS_40;
            const { default: __VLS_42 } = __VLS_nonNull(__VLS_40.slots);
            // @ts-ignore
            [];
            // @ts-ignore
            [];
            let __VLS_43;
            /** @ts-ignore @type { | typeof AlertDialogFooter | typeof AlertDialogFooter} */
            AlertDialogFooter;
            // @ts-ignore
            const __VLS_44 = __VLS_asFunctionalComponent1(__VLS_43, new {}({}));
            const __VLS_45 = __VLS_44({}, ...__VLS_functionalComponentArgsRest(__VLS_44));
            var __VLS_46;
            const { default: __VLS_48 } = __VLS_nonNull(__VLS_46.slots);
            let __VLS_49;
            /** @ts-ignore @type { | typeof AlertDialogCancel | typeof AlertDialogCancel} */
            AlertDialogCancel;
            // @ts-ignore
            const __VLS_50 = __VLS_asFunctionalComponent1(__VLS_49, new {}({}));
            const __VLS_51 = __VLS_50({}, ...__VLS_functionalComponentArgsRest(__VLS_50));
            var __VLS_52;
            const { default: __VLS_54 } = __VLS_nonNull(__VLS_52.slots);
            // @ts-ignore
            [];
            let __VLS_55;
            /** @ts-ignore @type { | typeof AlertDialogAction | typeof AlertDialogAction} */
            AlertDialogAction;
            // @ts-ignore
            const __VLS_56 = __VLS_asFunctionalComponent1(__VLS_55, new {}({
                // @ts-ignore
                ...{ 'onClick': {} },
            }));
            const __VLS_57 = __VLS_56({
                ...{ 'onClick': {} },
            }, ...__VLS_functionalComponentArgsRest(__VLS_56));
            let __VLS_60;
            const __VLS_61 = {
                /** @type {typeof __VLS_60.click} */
                onClick: (...[$event]) => {
                    void $event;
                    if (!!(isLoading.value))
                        throw 0;
                    if (!!(apps.value.length === 0))
                        throw 0;
                    return (__VLS_unwrap(revokeApp, {})[0](app.appId));
                    // @ts-ignore
                    [revokeApp,];
                },
            };
            void __VLS_61;
            var __VLS_58;
            var __VLS_59;
            const { default: __VLS_62 } = __VLS_nonNull(__VLS_58.slots);
            // @ts-ignore
            [];
            // @ts-ignore
            [];
            // @ts-ignore
            [];
            // @ts-ignore
            [];
            // @ts-ignore
            [];
        }
    }
    // @ts-ignore
    [];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({});
export default {};
