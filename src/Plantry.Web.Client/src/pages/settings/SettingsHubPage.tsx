import { Link } from 'react-router-dom';
import { PageHeader, uiStyles } from '../../components/ui/Primitives';

const GROUPS = [
  {
    title: 'Household',
    items: [
      {
        to: '/settings/members',
        title: 'Members',
        desc: 'View household members, issue invite links, and revoke pending invites.',
      },
      {
        to: '/settings/currency',
        title: 'Display currency',
        desc: 'Choose the ISO 4217 currency used for budgets and newly recorded prices.',
      },
    ],
  },
  {
    title: 'Recipes & meal planning',
    items: [
      {
        to: '/settings/tags',
        title: 'Tags',
        desc: 'Organize Diet, Protein, Flavor, and Cuisine tags and inspect recipe metadata gaps.',
      },
      {
        to: '/settings/meal-slots',
        title: 'Meal slots',
        desc: 'Configure daily meal slots, order, default attendees, and auto-plan inclusion.',
      },
      {
        to: '/settings/preferences',
        title: 'Dietary preferences',
        desc: 'Set your personal stance (Required through Restricted) on household food tags.',
      },
      {
        to: '/settings/meal-planning',
        title: 'Meal planning defaults',
        desc: 'Set default weekly budget and Waste / Cost / Variety planning weights.',
      },
    ],
  },
  {
    title: 'Pantry, AI & deals',
    items: [
      {
        to: '/settings/pantry',
        title: 'Pantry settings',
        desc: 'Set the expiring-soon horizon, default storage location, and homemade category.',
      },
      {
        to: '/settings/expiry',
        title: 'Expiry defaults',
        desc: 'Configure household-wide default due-days after freezing and after thawing.',
      },
      {
        to: '/settings/ai',
        title: 'AI assistance',
        desc: 'Enable or disable household assistive-AI suggestions.',
      },
      {
        to: '/settings/stores',
        title: 'Stores & deals',
        desc: 'Subscribe to local store flyers, check pull freshness, and pause or resume stores.',
      },
    ],
  },
];

export function SettingsHubPage() {
  return (
    <div className={uiStyles.page}>
      <PageHeader
        title="Settings"
        subtitle="Manage your household, planning defaults, pantry rules, and store subscriptions."
      />
      {GROUPS.map((group) => (
        <section key={group.title} style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <h2 className={uiStyles.eyebrow}>{group.title}</h2>
          <div className={uiStyles.hubGrid}>
            {group.items.map((item) => (
              <Link key={item.to} to={item.to} className={uiStyles.hubCard}>
                <span className={uiStyles.hubCardTitle}>{item.title}</span>
                <span className={uiStyles.hubCardDesc}>{item.desc}</span>
              </Link>
            ))}
          </div>
        </section>
      ))}
    </div>
  );
}
