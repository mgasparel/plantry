import { Link } from 'react-router-dom';
import { PageHeader, uiStyles } from '../../components/ui/Primitives';

const CATALOG_SECTIONS = [
  {
    to: '/catalog/units',
    title: 'Units',
    desc: 'Measurement units, display style (decimal vs fraction), and metric/US system labels.',
  },
  {
    to: '/catalog/categories',
    title: 'Categories',
    desc: 'Pantry & shopping categories, default expiry days, and manual display ordering.',
  },
  {
    to: '/catalog/locations',
    title: 'Locations',
    desc: 'Storage locations across your kitchen (ambient vs frozen).',
  },
  {
    to: '/catalog/products/create',
    title: 'New product',
    desc: 'Create a catalog product with its default unit, category, and storage location.',
  },
];

export function CatalogHubPage() {
  return (
    <div className={uiStyles.page}>
      <PageHeader
        title="Catalog"
        subtitle="Manage the units, categories, locations, and product definitions shared across your pantry and recipes."
      />
      <div className={uiStyles.hubGrid}>
        {CATALOG_SECTIONS.map((item) => (
          <Link key={item.to} to={item.to} className={uiStyles.hubCard}>
            <span className={uiStyles.hubCardTitle}>{item.title}</span>
            <span className={uiStyles.hubCardDesc}>{item.desc}</span>
          </Link>
        ))}
      </div>
    </div>
  );
}
