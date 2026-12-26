import { Redirect } from "expo-router";
import { useTranslation } from "react-i18next";
import { BrandDraftProvider } from "@/components/admin/settings/BrandDraftContext";
import { BrandPreview } from "@/components/admin/settings/BrandPreview";
import { BrandSettingsCard } from "@/components/admin/settings/BrandSettingsCard";
import { ContactSettingsCard } from "@/components/admin/settings/ContactSettingsCard";
import { FooterSettingsCard } from "@/components/admin/settings/FooterSettingsCard";
import { HeaderImageCard } from "@/components/admin/settings/HeaderImageCard";
import { HighlightsCard } from "@/components/admin/settings/HighlightsCard";
import { SettingsPage, useSettingsPalette } from "@/components/admin/settings/SettingsPage";
import PageLoader from "@/components/common/PageLoader";
import { useAuth, useCan } from "@/context/AuthContext";

export default function BrandSettingsScreen() {
  const { status } = useAuth();
  const canManageBrand = useCan("manage:brand");

  if (status === "loading") return <PageLoader />;
  if (!canManageBrand) return <Redirect href="/admin/settings/account" />;

  return <BrandSettingsContent />;
}

function BrandSettingsContent() {
  const { t } = useTranslation();
  const palette = useSettingsPalette();

  return (
    <BrandDraftProvider>
      <SettingsPage
        title={t("admin.settings.brandRoute.title")}
        subtitle={t("admin.settings.brandRoute.subtitle")}
        aside={<BrandPreview {...palette} />}
      >
        <BrandSettingsCard {...palette} />
        <HeaderImageCard {...palette} />
        <ContactSettingsCard {...palette} />
        <HighlightsCard {...palette} />
        <FooterSettingsCard {...palette} />
      </SettingsPage>
    </BrandDraftProvider>
  );
}
