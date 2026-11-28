/* ============================================================================
   00 — the database
   ----------------------------------------------------------------------------
   Creates the empty VoltDB database, when it does not exist yet.

   Run this first (or let the all-in-one script do it), then 01 … 05 in order.

   Plain CREATE statements only: every key, default, check and foreign key
   is declared inside its CREATE TABLE, tables are created in foreign-key
   order, and nothing is ALTERed.

   Generated from db/test/000_baseline_users_learningcontent.sql +
   db/migrations 000 … 018_known_limits.sql.
   Do not edit by hand: change the schema with a new migration, then
   regenerate (db/schema/README.md). An integration test compares a database
   built from these scripts with one built by the migrations.
   ============================================================================ */

USE [master];
GO

IF DB_ID(N'VoltDB') IS NULL
    CREATE DATABASE [VoltDB] COLLATE SQL_Latin1_General_CP1_CI_AS;
GO
