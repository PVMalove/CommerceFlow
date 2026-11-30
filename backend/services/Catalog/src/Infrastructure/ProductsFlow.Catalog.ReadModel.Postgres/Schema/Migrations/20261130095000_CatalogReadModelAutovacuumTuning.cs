using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema.Migrations
{
    /// <inheritdoc />
    public partial class CatalogReadModelAutovacuumTuning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Таблица карточек испытывает частые UPDATE от проекторов Catalog/Inventory/Order:
            // fillfactor=85 включает HOT-обновления на той же странице, а пониженные пороги autovacuum
            // удерживают dead tuples и размер частичных B-Tree индексов в стабильном диапазоне.
            migrationBuilder.Sql("""
                                 ALTER TABLE catalog_product_cards SET (
                                     fillfactor = 85,
                                     autovacuum_vacuum_scale_factor = 0.02,
                                     autovacuum_vacuum_threshold = 500,
                                     autovacuum_analyze_scale_factor = 0.01,
                                     autovacuum_analyze_threshold = 500
                                 );
                                 """);

            // Таблица владельцев небольшая, но часто обновляется и участвует в LEFT JOIN каждой выборки.
            migrationBuilder.Sql("""
                                 ALTER TABLE catalog_card_owners SET (
                                     fillfactor = 85,
                                     autovacuum_vacuum_scale_factor = 0.02,
                                     autovacuum_vacuum_threshold = 200,
                                     autovacuum_analyze_scale_factor = 0.01,
                                     autovacuum_analyze_threshold = 200
                                 );
                                 """);

            // Журнал дедупликации продаж — append-only (преобладают INSERT, TTL запрещён для безопасного replay):
            // настраиваем insert-autovacuum для своевременного обновления visibility map и статистики.
            migrationBuilder.Sql("""
                                 ALTER TABLE catalog_card_sales_events SET (
                                     autovacuum_vacuum_insert_scale_factor = 0.05,
                                     autovacuum_vacuum_insert_threshold = 1000,
                                     autovacuum_analyze_scale_factor = 0.02,
                                     autovacuum_analyze_threshold = 1000
                                 );
                                 """);

            migrationBuilder.Sql("""
                                 ALTER TABLE processed_read_model_events SET (
                                     autovacuum_vacuum_scale_factor = 0.02,
                                     autovacuum_vacuum_threshold = 500,
                                     autovacuum_analyze_scale_factor = 0.01,
                                     autovacuum_analyze_threshold = 500
                                 );
                                 """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 ALTER TABLE catalog_product_cards RESET (
                                     fillfactor,
                                     autovacuum_vacuum_scale_factor,
                                     autovacuum_vacuum_threshold,
                                     autovacuum_analyze_scale_factor,
                                     autovacuum_analyze_threshold
                                 );
                                 """);

            migrationBuilder.Sql("""
                                 ALTER TABLE catalog_card_owners RESET (
                                     fillfactor,
                                     autovacuum_vacuum_scale_factor,
                                     autovacuum_vacuum_threshold,
                                     autovacuum_analyze_scale_factor,
                                     autovacuum_analyze_threshold
                                 );
                                 """);

            migrationBuilder.Sql("""
                                 ALTER TABLE catalog_card_sales_events RESET (
                                     autovacuum_vacuum_insert_scale_factor,
                                     autovacuum_vacuum_insert_threshold,
                                     autovacuum_analyze_scale_factor,
                                     autovacuum_analyze_threshold
                                 );
                                 """);

            migrationBuilder.Sql("""
                                 ALTER TABLE processed_read_model_events RESET (
                                     autovacuum_vacuum_scale_factor,
                                     autovacuum_vacuum_threshold,
                                     autovacuum_analyze_scale_factor,
                                     autovacuum_analyze_threshold
                                 );
                                 """);
        }
    }
}
