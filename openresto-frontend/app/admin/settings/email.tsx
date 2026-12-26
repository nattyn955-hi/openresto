import { View } from "react-native";
import { Redirect } from "expo-router";
import { useTranslation } from "react-i18next";
import { EmailDeliveryPanel } from "@/components/admin/settings/EmailDeliveryPanel";
import { EmailPreviewPanel } from "@/components/admin/settings/EmailPreviewPanel";
import { EmailSettingsCard } from "@/components/admin/settings/EmailSettingsCard";
import { PushNotificationsCard } from "@/components/admin/settings/PushNotificationsCard";
import { SettingsPage, useSettingsPalette } from "@/components/admin/settings/SettingsPage";
import PageLoader from "@/components/common/PageLoader";
import { useAuth, useCan } from "@/context/AuthContext";
import { useAppTheme } from "@/hooks/use-app-theme";
import { useEmailSettings } from "@/hooks/use-email-settings";
import { styles } from "@/components/admin/settings/settings.styles";

export default function EmailSettingsScreen() {
  const { status } = useAuth();
  const canManageEmailPush = useCan("manage:email-push");

  if (status === "loading") return <PageLoader />;
  if (!canManageEmailPush) return <Redirect href="/admin/settings/account" />;

  return <EmailSettingsContent />;
}

function EmailSettingsContent() {
  const { t } = useTranslation();
  const palette = useSettingsPalette();
  const { isDark } = useAppTheme();
  // Owned here so the form and the panels beside it stay one source of truth.
  const email = useEmailSettings();

  return (
    <SettingsPage
      title={t("admin.settings.emailRoute.title")}
      subtitle={t("admin.settings.emailRoute.subtitle")}
      aside={
        <View style={styles.asideStack}>
          <EmailDeliveryPanel {...palette} isDark={isDark} email={email} />
          <EmailPreviewPanel {...palette} isDark={isDark} email={email} />
        </View>
      }
    >
      <EmailSettingsCard {...palette} isDark={isDark} email={email} />
      <PushNotificationsCard />
    </SettingsPage>
  );
}
